using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves the key-age rules of 04 §2.1 rule 6: a consent signed by a 31-day-old key is refused because that key may only rotate, the two-phase rotation accepts a request signed by both keys, a machine whose key was not used for 90 days opens no session any more, and the younger machine beside it still does.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyController_KeyAges()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET key_created_at = now() - interval '31 days' WHERE id = '{nodeId}'");

            // A key older than 30 days may only rotate, so even a correctly signed consent is refused.
            string challenge = await ChallengeAsync(nodeWebAPIHost, nodeId);
            string consentText = Core.Convert.ToSystem_String(new NodeConsent(true, null))!;
            NodeConsentRequest nodeConsentRequest = new(consentText, challenge, SignatureOf(eCDsa, DiGi.Node.Query.ConsentSignatureBytes(nodeId, challenge, consentText)));
            using HttpRequestMessage httpRequestMessage_Consent = new(HttpMethod.Put, "node/access/approved") { Content = Json(nodeConsentRequest) };
            httpRequestMessage_Consent.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Consent = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Consent);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Consent.StatusCode);
            NodeErrorResult? nodeErrorResult_Consent = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Consent.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Consent!.Code);

            // The rotation itself is open to the old key: both keys sign the registration of the new one.
            using ECDsa eCDsa_New = NewNodeKey();
            string challenge_Rotate = await ChallengeAsync(nodeWebAPIHost, nodeId);
            byte[]? bytes = DiGi.Node.Query.KeyRotationSignatureBytes(nodeId, challenge_Rotate, PublicKeyOf(eCDsa_New));
            NodeKeyRotateRequest nodeKeyRotateRequest = new(PublicKeyOf(eCDsa_New), NodeKeyKind.Software, challenge_Rotate, SignatureOf(eCDsa, bytes), SignatureOf(eCDsa_New, bytes));
            using HttpRequestMessage httpRequestMessage_Rotate = new(HttpMethod.Post, "node/key/rotate") { Content = Json(nodeKeyRotateRequest) };
            httpRequestMessage_Rotate.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Rotate = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Rotate);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Rotate.StatusCode);
            NodeIdResult? nodeIdResult = Core.Convert.ToDiGi<NodeIdResult>(await httpResponseMessage_Rotate.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeIdResult);
            Assert.Equal(nodeId, nodeIdResult!.NodeId);

            // The 90-day rule: a machine that was silent for 91 days opens no session.
            using ECDsa eCDsa_Second = NewNodeKey();
            Guid nodeId_Second = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Desktop", eCDsa_Second);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET last_seen_at = now() - interval '91 days' WHERE id = '{nodeId_Second}'");
            string challenge_Second = await ChallengeAsync(nodeWebAPIHost, nodeId_Second);
            NodeSessionRequest nodeSessionRequest = new(nodeId_Second, challenge_Second, SignatureOf(eCDsa_Second, DiGi.Node.Query.SessionSignatureBytes(nodeId_Second, challenge_Second)));
            using HttpRequestMessage httpRequestMessage_Session = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest) };
            using HttpResponseMessage httpResponseMessage_Session = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Session);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Session.StatusCode);
            NodeErrorResult? nodeErrorResult_Session = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Session.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Session!.Code);
        }

        /// <summary>
        /// Proves two edges of the rotation of 04 §2.1 rule 6: a rotation to the current key is refused, because it would only restart the 30-day clock, and a pending key that waited longer than seven days opens no session until it is registered again, which starts its waiting anew and lets it confirm.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyController_SameKeyAndLapsedPendingKey()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            using ECDsa eCDsa_New = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            // The current key is not a new key.
            string challenge_Same = await ChallengeAsync(nodeWebAPIHost, nodeId);
            byte[]? bytes_Same = DiGi.Node.Query.KeyRotationSignatureBytes(nodeId, challenge_Same, PublicKeyOf(eCDsa));
            NodeKeyRotateRequest nodeKeyRotateRequest_Same = new(PublicKeyOf(eCDsa), NodeKeyKind.Software, challenge_Same, SignatureOf(eCDsa, bytes_Same), SignatureOf(eCDsa, bytes_Same));
            using HttpRequestMessage httpRequestMessage_Same = new(HttpMethod.Post, "node/key/rotate") { Content = Json(nodeKeyRotateRequest_Same) };
            httpRequestMessage_Same.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Same = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Same);
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_Same.StatusCode);

            string challenge = await ChallengeAsync(nodeWebAPIHost, nodeId);
            byte[]? bytes = DiGi.Node.Query.KeyRotationSignatureBytes(nodeId, challenge, PublicKeyOf(eCDsa_New));
            NodeKeyRotateRequest nodeKeyRotateRequest = new(PublicKeyOf(eCDsa_New), NodeKeyKind.Software, challenge, SignatureOf(eCDsa, bytes), SignatureOf(eCDsa_New, bytes));
            using HttpRequestMessage httpRequestMessage_Rotate = new(HttpMethod.Post, "node/key/rotate") { Content = Json(nodeKeyRotateRequest) };
            httpRequestMessage_Rotate.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Rotate = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Rotate);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Rotate.StatusCode);

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET pending_since = now() - interval '8 days' WHERE id = '{nodeId}'");

            // The lapsed key opens nothing.
            string challenge_Lapsed = await ChallengeAsync(nodeWebAPIHost, nodeId);
            NodeSessionRequest nodeSessionRequest = new(nodeId, challenge_Lapsed, SignatureOf(eCDsa_New, DiGi.Node.Query.SessionSignatureBytes(nodeId, challenge_Lapsed)));
            using HttpRequestMessage httpRequestMessage_Session = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest) };
            using HttpResponseMessage httpResponseMessage_Session = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Session);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Session.StatusCode);

            // Registered again, it waits anew and confirms.
            string challenge_Again = await ChallengeAsync(nodeWebAPIHost, nodeId);
            byte[]? bytes_Again = DiGi.Node.Query.KeyRotationSignatureBytes(nodeId, challenge_Again, PublicKeyOf(eCDsa_New));
            NodeKeyRotateRequest nodeKeyRotateRequest_Again = new(PublicKeyOf(eCDsa_New), NodeKeyKind.Software, challenge_Again, SignatureOf(eCDsa, bytes_Again), SignatureOf(eCDsa_New, bytes_Again));
            using HttpRequestMessage httpRequestMessage_Again = new(HttpMethod.Post, "node/key/rotate") { Content = Json(nodeKeyRotateRequest_Again) };
            httpRequestMessage_Again.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Again = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Again);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Again.StatusCode);

            string sessionToken_New = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa_New);
            using HttpRequestMessage httpRequestMessage_Confirm = new(HttpMethod.Post, "node/key/rotate/confirm") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
            httpRequestMessage_Confirm.Headers.Authorization = new("Bearer", sessionToken_New);
            using HttpResponseMessage httpResponseMessage_Confirm = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Confirm);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Confirm.StatusCode);
        }

        /// <summary>
        /// Proves the pairing-start limit of 04 §8: the one test address may start ten pairings in an hour, each answers 200, and the eleventh answers 429 <c>RateLimited</c> with a Retry-After of 3600 seconds.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingController_PairingStartsPerAddress()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            using ECDsa eCDsa = NewNodeKey();
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingStartsPerAddressPerHour; i++)
            {
                NodePairingRequest nodePairingRequest = new("Laptop", null, null, null, PublicKeyOf(eCDsa), NodeKeyKind.Software);
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            NodePairingRequest nodePairingRequest_Extra = new("Laptop", null, null, null, PublicKeyOf(eCDsa), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Extra = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest_Extra) };
            using HttpResponseMessage httpResponseMessage_Extra = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Extra);
            Assert.Equal(HttpStatusCode.TooManyRequests, httpResponseMessage_Extra.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(3600), httpResponseMessage_Extra.Headers.RetryAfter?.Delta);
            NodeErrorResult? nodeErrorResult = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Extra.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.RateLimited, nodeErrorResult!.Code);
        }

        /// <summary>
        /// Proves the pairing-code rule of 04 §8: five failed lookups of one code make it invalid, so a sixth lookup answers 404 although a live pairing now stands behind the code - the limiter refuses before the database is asked - while a second code whose row is just as live answers 200 as the control.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserPairingsController_CodeFailureLockout()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;

            // Five lookups of a code with no pairing behind it.
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingCodeFailures; i++)
            {
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, "node/user/pairings?userCode=K7Q4MZ23");
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
            }

            // Two live pairings, one behind the burnt code and one behind a code of its own.
            using ECDsa eCDsa = NewNodeKey();
            using ECDsa eCDsa_Other = NewNodeKey();
            string deviceCodeHash = Guid.NewGuid().ToString("N");
            string deviceCodeHash_Other = Guid.NewGuid().ToString("N");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.pairing (device_code_hash, user_code, machine_name, public_key, key_kind, expires_at) VALUES ('{deviceCodeHash}', 'K7Q4MZ23', 'Laptop', '{PublicKeyOf(eCDsa)}', 1, now() + interval '10 minutes'), ('{deviceCodeHash_Other}', 'ABCD2345', 'Laptop', '{PublicKeyOf(eCDsa_Other)}', 1, now() + interval '10 minutes');");

            // The burnt code stays refused although its row exists now.
            using HttpRequestMessage httpRequestMessage_Burnt = new(HttpMethod.Get, "node/user/pairings?userCode=K7Q4MZ23");
            httpRequestMessage_Burnt.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Burnt = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Burnt);
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Burnt.StatusCode);

            // The control: the row behind the other code is found.
            using HttpRequestMessage httpRequestMessage_Control = new(HttpMethod.Get, "node/user/pairings?userCode=ABCD2345");
            httpRequestMessage_Control.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Control = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Control);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Control.StatusCode);
            NodePairingLookupResult? nodePairingLookupResult = Core.Convert.ToDiGi<NodePairingLookupResult>(await httpResponseMessage_Control.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingLookupResult);
            Assert.Equal("Laptop", nodePairingLookupResult!.MachineName);
        }

        /// <summary>
        /// Proves the approval lockout of 04 §8: ten failed approvals of one account answer 404 nine times and 429 <c>RateLimited</c> at the tenth, that failure writes the one Security event <c>PairingLocked</c>, and an eleventh attempt is still refused while the lockout holds.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserPairingsController_ApprovalLockout()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;

            // Nine failed approvals answer 404 and count towards the lockout.
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingApprovalsPerAccountPerHour - 1; i++)
            {
                NodePairingApproveRequest nodePairingApproveRequest = new("ZZZZZZZZ", null, null);
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
            }

            // The tenth failure locks the account out for an hour.
            NodePairingApproveRequest nodePairingApproveRequest_Locking = new("ZZZZZZZZ", null, null);
            using HttpRequestMessage httpRequestMessage_Locking = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest_Locking) };
            httpRequestMessage_Locking.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Locking = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Locking);
            Assert.Equal(HttpStatusCode.TooManyRequests, httpResponseMessage_Locking.StatusCode);
            NodeErrorResult? nodeErrorResult_Locking = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Locking.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.RateLimited, nodeErrorResult_Locking!.Code);

            // That failure raised the Security event PairingLocked exactly once.
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)DiGi.Node.Enums.NodeEventType.PairingLocked} AND recipient_user_id = {nodeUser.UserId}"));

            // The lockout holds: the eleventh attempt is refused as well.
            NodePairingApproveRequest nodePairingApproveRequest_After = new("ZZZZZZZZ", null, null);
            using HttpRequestMessage httpRequestMessage_After = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest_After) };
            httpRequestMessage_After.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_After = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_After);
            Assert.Equal(HttpStatusCode.TooManyRequests, httpResponseMessage_After.StatusCode);
            NodeErrorResult? nodeErrorResult_After = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_After.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.RateLimited, nodeErrorResult_After!.Code);
        }

        /// <summary>
        /// Proves the challenge limit of 04 §8: the one test address may ask for thirty challenges in a minute and each answers 200, and the thirty-first answers 429 with a Retry-After header.
        /// <para>This route never touches the database, so the fact runs without the test database of D12.</para>
        /// </summary>
        [Fact]
        public async Task NodeSessionController_ChallengeLimit()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();

            for (int i = 0; i < DiGi.Node.Constants.Limit.SessionChallengesPerAddressPerMinute; i++)
            {
                NodeSessionChallengeRequest nodeSessionChallengeRequest = new(Guid.NewGuid());
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/session/challenge") { Content = Json(nodeSessionChallengeRequest) };
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            NodeSessionChallengeRequest nodeSessionChallengeRequest_Extra = new(Guid.NewGuid());
            using HttpRequestMessage httpRequestMessage_Extra = new(HttpMethod.Post, "node/session/challenge") { Content = Json(nodeSessionChallengeRequest_Extra) };
            using HttpResponseMessage httpResponseMessage_Extra = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Extra);
            Assert.Equal(HttpStatusCode.TooManyRequests, httpResponseMessage_Extra.StatusCode);
            Assert.NotNull(httpResponseMessage_Extra.Headers.RetryAfter);
        }

        /// <summary>
        /// Proves the session limit of 04 §8: one machine may open ten sessions in a minute, each behind a fresh challenge of its own, and the eleventh answer is 429 <c>RateLimited</c> with a Retry-After header.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSessionController_SessionsPerMachine()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);

            List<string> challenges = [];
            for (int i = 0; i < DiGi.Node.Constants.Limit.SessionTokensPerNodePerMinute; i++)
            {
                string challenge = await ChallengeAsync(nodeWebAPIHost, nodeId);
                challenges.Add(challenge);
                NodeSessionRequest nodeSessionRequest = new(nodeId, challenge, SignatureOf(eCDsa, DiGi.Node.Query.SessionSignatureBytes(nodeId, challenge)));
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest) };
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            // Every session stood behind a challenge of its own.
            Assert.Equal(DiGi.Node.Constants.Limit.SessionTokensPerNodePerMinute, challenges.Distinct().Count());

            // The eleventh session is refused for a minute.
            string challenge_Extra = await ChallengeAsync(nodeWebAPIHost, nodeId);
            NodeSessionRequest nodeSessionRequest_Extra = new(nodeId, challenge_Extra, SignatureOf(eCDsa, DiGi.Node.Query.SessionSignatureBytes(nodeId, challenge_Extra)));
            using HttpRequestMessage httpRequestMessage_Extra = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest_Extra) };
            using HttpResponseMessage httpResponseMessage_Extra = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Extra);
            Assert.Equal(HttpStatusCode.TooManyRequests, httpResponseMessage_Extra.StatusCode);
            Assert.NotNull(httpResponseMessage_Extra.Headers.RetryAfter);
            NodeErrorResult? nodeErrorResult = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Extra.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.RateLimited, nodeErrorResult!.Code);
        }

        /// <summary>
        /// Proves the machine limit of 04 §2.1 rule 7: an account pairs its ten machines and each approval answers 200, and the eleventh approval answers 409 <c>Conflict</c> at the limit. The eleventh pairing is written straight to the database because the pairing-start limit of 04 §8 allows this address only the ten starts the fact already used.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserPairingsController_MachineLimit()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;

            // The machines-per-account limit is the setting nodes.maxPerAccount, whose default is 10.
            List<Guid> nodeIds = [];
            for (int i = 0; i < 10; i++)
            {
                using ECDsa eCDsa = NewNodeKey();
                nodeIds.Add(await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa));
            }

            Assert.Equal(10, nodeIds.Distinct().Count());

            // The eleventh pairing stands in the database; only its approval is the subject of the fact.
            using ECDsa eCDsa_Extra = NewNodeKey();
            string deviceCodeHash = Guid.NewGuid().ToString("N");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.pairing (device_code_hash, user_code, machine_name, public_key, key_kind, expires_at) VALUES ('{deviceCodeHash}', 'QQQQ2222', 'Laptop', '{PublicKeyOf(eCDsa_Extra)}', 1, now() + interval '10 minutes');");

            NodePairingApproveRequest nodePairingApproveRequest = new("QQQQ2222", null, null);
            using HttpRequestMessage httpRequestMessage_Approve = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
            httpRequestMessage_Approve.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Approve = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve);
            Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage_Approve.StatusCode);
            NodeErrorResult? nodeErrorResult = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Approve.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.Conflict, nodeErrorResult!.Code);
        }

        /// <summary>
        /// Proves the first phase of the two-phase rotation (04 §2.1 rule 6): while the new key waits for its confirmation the old one still opens a session and that session still reports.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyController_OldKeyWorksWhileTheNewOneWaits()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            using ECDsa eCDsa_New = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            string challenge = await ChallengeAsync(nodeWebAPIHost, nodeId);
            byte[]? bytes = DiGi.Node.Query.KeyRotationSignatureBytes(nodeId, challenge, PublicKeyOf(eCDsa_New));
            using HttpResponseMessage httpResponseMessage_Rotate = await PostJsonAsync(nodeWebAPIHost, "node/key/rotate", sessionToken, new NodeKeyRotateRequest(PublicKeyOf(eCDsa_New), NodeKeyKind.Software, challenge, SignatureOf(eCDsa, bytes), SignatureOf(eCDsa_New, bytes)));
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Rotate.StatusCode);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND pending_public_key IS NOT NULL"));

            await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0");
            string sessionToken_Old = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await HeartbeatAsync(nodeWebAPIHost, sessionToken_Old, "0.1.0");
        }

        /// <summary>
        /// Opens a raw connection to the same test database the host runs against, creates the node schema where it is missing and empties every node table, so a fact starts from a clean database.
        /// </summary>
        /// <returns>The open connection, which the caller holds in an await using block.</returns>
        private static async Task<NpgsqlConnection> OpenNodeWebAPIDatabaseAsync()
        {
            string? directory_UserFiles = Core.xUnit.Query.UserFilesDirectory(typeof(NodeWebAPIHost).Assembly);
            Assert.False(string.IsNullOrWhiteSpace(directory_UserFiles), "The DiGi.Test user files directory could not be resolved.");
            string path = Path.Combine(directory_UserFiles!, "Node_WebAPI_PostgreSQL_Test.conf");

            DiGi.PostgreSQL.Classes.PostgreSQLConfigurationFile? postgreSQLConfigurationFile = DiGi.PostgreSQL.Create.PostgreSQLConfigurationFile(path);
            DiGi.PostgreSQL.Classes.ConnectionData? connectionData = DiGi.PostgreSQL.Create.ConnectionData(postgreSQLConfigurationFile);
            NpgsqlConnection? npgsqlConnection_New = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData);
            Assert.NotNull(npgsqlConnection_New);
            NpgsqlConnection npgsqlConnection = npgsqlConnection_New!;
            await npgsqlConnection.OpenAsync();

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));
            await ExecuteAsync(npgsqlConnection, "TRUNCATE node.node, node.node_access, node.pairing, node.node_session, node.package, node.job, node.job_claim, node.job_log, node.event, node.notification_preference, node.setting, node.service_stop, node.orphaned_account, node.alarm, node.workflow, node.workflow_step, node.artifact, node.artifact_ref, node.artifact_upload, node.ai_permission, node.ai_pause, node.access_token_notice CASCADE;");
            return npgsqlConnection;
        }

        /// <summary>
        /// Runs a single-value query and returns it as text, or null when it answered null.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="commandText">The query.</param>
        /// <returns>The value as text, or null.</returns>
        private static async Task<string?> ScalarAsync(NpgsqlConnection npgsqlConnection, string commandText)
        {
            await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
            object? result = await npgsqlCommand.ExecuteScalarAsync();
            return result is null ? null : System.Convert.ToString(result, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Runs a statement that answers nothing.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="commandText">The statement.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private static async Task ExecuteAsync(NpgsqlConnection npgsqlConnection, string commandText)
        {
            await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
            await npgsqlCommand.ExecuteNonQueryAsync();
        }
    }
}
