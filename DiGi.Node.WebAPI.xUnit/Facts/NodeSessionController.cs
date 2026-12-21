using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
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
        /// Proves that challenges and signature purposes are single use (04 §2.5, 04 §2.6): two challenges of one machine differ, a challenge opens one session and is gone whatever the caller sends next, the pairing text and the session text are refused on each other's route, and a rotation whose body was changed after signing is refused because the signatures cover the new key that is actually sent.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSessionController_ChallengesAndPurposesAreSingleUse()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);

            // Each call makes a new challenge and several may be outstanding.
            string challenge_First = await ChallengeAsync(nodeWebAPIHost, nodeId);
            string challenge_Second = await ChallengeAsync(nodeWebAPIHost, nodeId);
            Assert.NotEqual(challenge_First, challenge_Second);

            // The signature over the first challenge opens a session.
            string signature_First = SignatureOf(eCDsa, DiGi.Node.Query.SessionSignatureBytes(nodeId, challenge_First));
            NodeSessionRequest nodeSessionRequest_First = new(nodeId, challenge_First, signature_First);
            using HttpRequestMessage httpRequestMessage_First = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest_First) };
            using HttpResponseMessage httpResponseMessage_First = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_First);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_First.StatusCode);

            // The same challenge is gone now, whatever the caller sends with it.
            NodeSessionRequest nodeSessionRequest_Reused = new(nodeId, challenge_First, signature_First);
            using HttpRequestMessage httpRequestMessage_Reused = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest_Reused) };
            using HttpResponseMessage httpResponseMessage_Reused = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Reused);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Reused.StatusCode);
            NodeErrorResult? nodeErrorResult_Reused = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Reused.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Reused!.Code);

            // A second, fresh challenge signed the same way works.
            string challenge_Third = await ChallengeAsync(nodeWebAPIHost, nodeId);
            NodeSessionRequest nodeSessionRequest_Third = new(nodeId, challenge_Third, SignatureOf(eCDsa, DiGi.Node.Query.SessionSignatureBytes(nodeId, challenge_Third)));
            using HttpRequestMessage httpRequestMessage_Third = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest_Third) };
            using HttpResponseMessage httpResponseMessage_Third = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Third);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Third.StatusCode);

            // The session text is not a pairing proof: a pairing polled with a signature over the session text is refused.
            using ECDsa eCDsa_Other = NewNodeKey();
            NodePairingRequest nodePairingRequest = new("Desktop", null, null, null, PublicKeyOf(eCDsa_Other), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Pairing = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
            using HttpResponseMessage httpResponseMessage_Pairing = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Pairing);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Pairing.StatusCode);
            NodePairingResult? nodePairingResult = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Pairing.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult);

            NodePairingTokenRequest nodePairingTokenRequest = new(nodePairingResult!.DeviceCode, SignatureOf(eCDsa_Other, DiGi.Node.Query.SessionSignatureBytes(Guid.NewGuid(), "x")));
            using HttpRequestMessage httpRequestMessage_Poll = new(HttpMethod.Post, "node/pairings/token") { Content = Json(nodePairingTokenRequest) };
            using HttpResponseMessage httpResponseMessage_Poll = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Poll);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Poll.StatusCode);
            NodeErrorResult? nodeErrorResult_Poll = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Poll.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Poll!.Code);

            // The pairing text is not a session proof either.
            string challenge_Fourth = await ChallengeAsync(nodeWebAPIHost, nodeId);
            NodeSessionRequest nodeSessionRequest_WrongPurpose = new(nodeId, challenge_Fourth, SignatureOf(eCDsa, DiGi.Node.Query.PairingSignatureBytes(nodePairingResult.DeviceCode)));
            using HttpRequestMessage httpRequestMessage_WrongPurpose = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest_WrongPurpose) };
            using HttpResponseMessage httpResponseMessage_WrongPurpose = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_WrongPurpose);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_WrongPurpose.StatusCode);
            NodeErrorResult? nodeErrorResult_WrongPurpose = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_WrongPurpose.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_WrongPurpose!.Code);

            // A body changed after signing is refused: the signatures cover the new key that is sent, and this one
            // carries a different key.
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            string challenge_Fifth = await ChallengeAsync(nodeWebAPIHost, nodeId);
            using ECDsa eCDsa_New = NewNodeKey();
            using ECDsa eCDsa_Tampered = NewNodeKey();
            byte[]? bytes = DiGi.Node.Query.KeyRotationSignatureBytes(nodeId, challenge_Fifth, PublicKeyOf(eCDsa_New));
            NodeKeyRotateRequest nodeKeyRotateRequest = new(PublicKeyOf(eCDsa_Tampered), NodeKeyKind.Software, challenge_Fifth, SignatureOf(eCDsa, bytes), SignatureOf(eCDsa_New, bytes));
            using HttpRequestMessage httpRequestMessage_Rotate = new(HttpMethod.Post, "node/key/rotate") { Content = Json(nodeKeyRotateRequest) };
            httpRequestMessage_Rotate.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Rotate = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Rotate);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Rotate.StatusCode);
            NodeErrorResult? nodeErrorResult_Rotate = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Rotate.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Rotate!.Code);
        }

        /// <summary>
        /// Proves the session token contract of 04 §2.5: the answer is a 15-minute <c>digi_node_</c> token of which only its SHA-256 is stored, the token text is never written to the database, the pairing row of the machine is deleted at its first session, and the machine token is refused on the user routes.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSessionController_SessionToken()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);

            string challenge = await ChallengeAsync(nodeWebAPIHost, nodeId);
            NodeSessionRequest nodeSessionRequest = new(nodeId, challenge, SignatureOf(eCDsa, DiGi.Node.Query.SessionSignatureBytes(nodeId, challenge)));
            using HttpRequestMessage httpRequestMessage_Session = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest) };
            using HttpResponseMessage httpResponseMessage_Session = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Session);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Session.StatusCode);
            NodeSessionResult? nodeSessionResult = Core.Convert.ToDiGi<NodeSessionResult>(await httpResponseMessage_Session.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeSessionResult);
            Assert.StartsWith("digi_node_", nodeSessionResult!.SessionToken);
            Assert.Equal(900, nodeSessionResult.ExpiresIn);
            string? sessionToken_Text = nodeSessionResult.SessionToken;
            Assert.False(string.IsNullOrWhiteSpace(sessionToken_Text));
            string sessionToken = sessionToken_Text!;

            // Only the SHA-256 of the token is stored, and the pairing row is gone with the first session.
            string sessionTokenHash = DiGi.Node.WebAPI.Query.SessionTokenHash(sessionToken)!;
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node_session WHERE token_hash = '{sessionTokenHash}'"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node_session WHERE token_hash = '{sessionToken}'"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.pairing WHERE node_id = '{nodeId}'"));

            // The machine token is refused on the user routes.
            using HttpRequestMessage httpRequestMessage_Lookup = new(HttpMethod.Get, "node/user/pairings?userCode=K7Q4MZ23");
            httpRequestMessage_Lookup.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Lookup = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Lookup);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Lookup.StatusCode);
        }

        /// <summary>
        /// Proves the rule of 04 §1 that a signature is a credential, not input: a machine session without a signature is refused with 401 <c>InvalidSignature</c> on all three signed operations - the consent, the rotation and the self-removal - while a removal whose challenge is signed by the machine key needs no session at all and revokes the machine.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSessionController_SignedRoutesNeedASignature()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            // The consent carries no challenge and no signature.
            string consentText = Core.Convert.ToSystem_String(new NodeConsent(true, null))!;
            NodeConsentRequest nodeConsentRequest = new(consentText, null, null);
            using HttpRequestMessage httpRequestMessage_Consent = new(HttpMethod.Put, "node/access/approved") { Content = Json(nodeConsentRequest) };
            httpRequestMessage_Consent.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Consent = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Consent);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Consent.StatusCode);
            NodeErrorResult? nodeErrorResult_Consent = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Consent.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Consent!.Code);

            // The rotation carries neither the old key's signature nor the new one's.
            using ECDsa eCDsa_New = NewNodeKey();
            NodeKeyRotateRequest nodeKeyRotateRequest = new(PublicKeyOf(eCDsa_New), NodeKeyKind.Software, null, null, null);
            using HttpRequestMessage httpRequestMessage_Rotate = new(HttpMethod.Post, "node/key/rotate") { Content = Json(nodeKeyRotateRequest) };
            httpRequestMessage_Rotate.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Rotate = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Rotate);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Rotate.StatusCode);
            NodeErrorResult? nodeErrorResult_Rotate = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Rotate.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Rotate!.Code);

            // The self-removal carries no challenge and no signature.
            NodeSelfRemoveRequest nodeSelfRemoveRequest = new(nodeId, null, null);
            using HttpRequestMessage httpRequestMessage_Remove = new(HttpMethod.Post, "node/nodes/self/remove") { Content = Json(nodeSelfRemoveRequest) };
            httpRequestMessage_Remove.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Remove = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Remove);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Remove.StatusCode);
            NodeErrorResult? nodeErrorResult_Remove = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Remove.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Remove!.Code);

            // The signature of the machine key is enough: no session is needed, and the machine is revoked.
            string challenge = await ChallengeAsync(nodeWebAPIHost, nodeId);
            NodeSelfRemoveRequest nodeSelfRemoveRequest_Signed = new(nodeId, challenge, SignatureOf(eCDsa, DiGi.Node.Query.RemovalSignatureBytes(nodeId, challenge)));
            using HttpRequestMessage httpRequestMessage_RemoveSigned = new(HttpMethod.Post, "node/nodes/self/remove") { Content = Json(nodeSelfRemoveRequest_Signed) };
            using HttpResponseMessage httpResponseMessage_RemoveSigned = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_RemoveSigned);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_RemoveSigned.StatusCode);
            NodeIdResult? nodeIdResult = Core.Convert.ToDiGi<NodeIdResult>(await httpResponseMessage_RemoveSigned.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeIdResult);
            Assert.Equal(nodeId, nodeIdResult!.NodeId);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND revoked_at IS NOT NULL"));
        }

        /// <summary>
        /// Proves that a value of the wrong kind on the anonymous routes of a machine is a bad request and not a server error.
        /// <para>The body is refused before the database is asked, so the fact runs without the test database of D12.</para>
        /// </summary>
        [Fact]
        public async Task NodeSessionController_WrongKindIsABadRequest()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();

            string[] paths = ["node/session/challenge", "node/session", "node/nodes/self/remove"];
            foreach (string path in paths)
            {
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, path) { Content = new StringContent("{\"NodeId\":\"abc\"}", System.Text.Encoding.UTF8, "application/json") };
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage.StatusCode);
            }
        }

        /// <summary>
        /// Asks the server for a fresh session challenge of a machine; the call must answer 200.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="nodeId">The machine the challenge is for.</param>
        /// <returns>The challenge text.</returns>
        private static async Task<string> ChallengeAsync(NodeWebAPIHost nodeWebAPIHost, Guid nodeId)
        {
            NodeSessionChallengeRequest nodeSessionChallengeRequest = new(nodeId);
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/session/challenge") { Content = Json(nodeSessionChallengeRequest) };
            using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            NodeSessionChallengeResult? nodeSessionChallengeResult = Core.Convert.ToDiGi<NodeSessionChallengeResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeSessionChallengeResult);
            string? challenge_Text = nodeSessionChallengeResult!.Challenge;
            Assert.False(string.IsNullOrWhiteSpace(challenge_Text));
            return challenge_Text!;
        }

        /// <summary>
        /// Opens a machine session the way the tray does: a fresh challenge signed by the node key; the call must answer 200.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="nodeId">The machine that opens the session.</param>
        /// <param name="eCDsa">The registered key of the machine.</param>
        /// <returns>The session token.</returns>
        private static async Task<string> SessionTokenAsync(NodeWebAPIHost nodeWebAPIHost, Guid nodeId, ECDsa eCDsa)
        {
            string challenge = await ChallengeAsync(nodeWebAPIHost, nodeId);
            NodeSessionRequest nodeSessionRequest = new(nodeId, challenge, SignatureOf(eCDsa, DiGi.Node.Query.SessionSignatureBytes(nodeId, challenge)));
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/session") { Content = Json(nodeSessionRequest) };
            using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            NodeSessionResult? nodeSessionResult = Core.Convert.ToDiGi<NodeSessionResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeSessionResult);
            string? sessionToken_Text = nodeSessionResult!.SessionToken;
            Assert.False(string.IsNullOrWhiteSpace(sessionToken_Text));
            return sessionToken_Text!;
        }
    }
}
