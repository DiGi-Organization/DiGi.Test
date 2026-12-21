using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves the end-to-end pairing of 04 §2: the tray starts a pairing and receives a device code and a user code shown as XXXX-XXXX with the documented lifetimes, the approval page shows the machine behind the code, a fresh session of its user approves it, and the signed poll of the device code answers the machine id - and answers the same id again within the two-minute repeat window.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingController_EndToEndPairing()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;

            // The tray starts the pairing and reads the codes and their lifetimes.
            NodePairingRequest nodePairingRequest = new("Laptop", null, null, null, PublicKeyOf(eCDsa), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Start = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
            using HttpResponseMessage httpResponseMessage_Start = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Start);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Start.StatusCode);
            NodePairingResult? nodePairingResult = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Start.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult);
            string? deviceCode_Text = nodePairingResult!.DeviceCode;
            Assert.False(string.IsNullOrWhiteSpace(deviceCode_Text));
            string deviceCode = deviceCode_Text!;
            string? userCode_Text = nodePairingResult.UserCode;
            Assert.False(string.IsNullOrWhiteSpace(userCode_Text));
            string userCode = userCode_Text!;
            Assert.Equal(9, userCode.Length);
            Assert.Equal('-', userCode[4]);
            Assert.Equal(600, nodePairingResult.ExpiresIn);
            Assert.Equal(5, nodePairingResult.Interval);

            // The approval page shows the machine behind the code.
            using HttpRequestMessage httpRequestMessage_Lookup = new(HttpMethod.Get, $"node/user/pairings?userCode={userCode}");
            httpRequestMessage_Lookup.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Lookup = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Lookup);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Lookup.StatusCode);
            NodePairingLookupResult? nodePairingLookupResult = Core.Convert.ToDiGi<NodePairingLookupResult>(await httpResponseMessage_Lookup.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingLookupResult);
            Assert.Equal("Laptop", nodePairingLookupResult!.MachineName);

            // A fresh session of the user approves the pairing.
            NodePairingApproveRequest nodePairingApproveRequest = new(userCode, null, null);
            using HttpRequestMessage httpRequestMessage_Approve = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
            httpRequestMessage_Approve.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Approve = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Approve.StatusCode);
            NodeIdResult? nodeIdResult = Core.Convert.ToDiGi<NodeIdResult>(await httpResponseMessage_Approve.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeIdResult);
            Guid nodeId = nodeIdResult!.NodeId;

            // The signed poll answers the machine id.
            NodePairingTokenRequest nodePairingTokenRequest = new(deviceCode, SignatureOf(eCDsa, DiGi.Node.Query.PairingSignatureBytes(deviceCode)));
            using HttpRequestMessage httpRequestMessage_Poll = new(HttpMethod.Post, "node/pairings/token") { Content = Json(nodePairingTokenRequest) };
            using HttpResponseMessage httpResponseMessage_Poll = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Poll);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Poll.StatusCode);
            NodeIdResult? nodeIdResult_Poll = Core.Convert.ToDiGi<NodeIdResult>(await httpResponseMessage_Poll.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeIdResult_Poll);
            Assert.Equal(nodeId, nodeIdResult_Poll!.NodeId);

            // A repeat within the two minutes of Duration.PairingRepeat answers the same id (the poll limiter
            // allows one poll per five seconds).
            await Task.Delay(TimeSpan.FromSeconds(5.5));
            using HttpRequestMessage httpRequestMessage_PollAgain = new(HttpMethod.Post, "node/pairings/token") { Content = Json(nodePairingTokenRequest) };
            using HttpResponseMessage httpResponseMessage_PollAgain = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_PollAgain);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_PollAgain.StatusCode);
            NodeIdResult? nodeIdResult_PollAgain = Core.Convert.ToDiGi<NodeIdResult>(await httpResponseMessage_PollAgain.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeIdResult_PollAgain);
            Assert.Equal(nodeId, nodeIdResult_PollAgain!.NodeId);
        }

        /// <summary>
        /// Proves the ownership wall of 04 §1 and 04 §2.2: a machine of another account is not there - an approval naming it as the machine to replace answers 404 and a removal answers 404 - and the machine survives both attempts untouched.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingController_ForeignMachineIsNotFound()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);

            // Another account approves a pairing of its own that names the machine as the one to replace.
            using ECDsa eCDsa_Other = NewNodeKey();
            NodePairingRequest nodePairingRequest_Other = new("Desktop", null, null, null, PublicKeyOf(eCDsa_Other), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Pairing = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest_Other) };
            using HttpResponseMessage httpResponseMessage_Pairing = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Pairing);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Pairing.StatusCode);
            NodePairingResult? nodePairingResult_Other = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Pairing.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult_Other);

            string token_Other = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser_Other.Email, DateTimeOffset.UtcNow)!;
            NodePairingApproveRequest nodePairingApproveRequest = new(nodePairingResult_Other!.UserCode, null, nodeId);
            using HttpRequestMessage httpRequestMessage_Approve = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
            httpRequestMessage_Approve.Headers.Authorization = new("Bearer", token_Other);
            using HttpResponseMessage httpResponseMessage_Approve = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve);
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Approve.StatusCode);
            NodeErrorResult? nodeErrorResult = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Approve.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotFound, nodeErrorResult!.Code);

            // The machine of the first account is still there.
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND revoked_at IS NULL"));

            // The other account cannot remove it either.
            using HttpRequestMessage httpRequestMessage_Delete = new(HttpMethod.Delete, $"node/user/nodes?id={nodeId}");
            httpRequestMessage_Delete.Headers.Authorization = new("Bearer", token_Other);
            using HttpResponseMessage httpResponseMessage_Delete = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Delete);
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Delete.StatusCode);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND revoked_at IS NULL"));
        }

        /// <summary>
        /// Proves the replacement contract of D118: only the machine the user named moves - the untouched machine keeps its grant and is not revoked - and an approval without a replacement moves nothing at all, which is shown on the kept machines as the control.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingController_WithoutReplacementNothingMoves()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;

            using ECDsa eCDsa_First = NewNodeKey();
            Guid nodeId_First = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa_First);
            using ECDsa eCDsa_Second = NewNodeKey();
            Guid nodeId_Second = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Desktop", eCDsa_Second);

            // A third machine takes the place of the first one.
            using ECDsa eCDsa_Third = NewNodeKey();
            NodePairingRequest nodePairingRequest_Third = new("Server", null, null, null, PublicKeyOf(eCDsa_Third), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Third = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest_Third) };
            using HttpResponseMessage httpResponseMessage_Third = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Third);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Third.StatusCode);
            NodePairingResult? nodePairingResult_Third = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Third.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult_Third);

            NodePairingApproveRequest nodePairingApproveRequest_Replaced = new(nodePairingResult_Third!.UserCode, null, nodeId_First);
            using HttpRequestMessage httpRequestMessage_Approve_Replaced = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest_Replaced) };
            httpRequestMessage_Approve_Replaced.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Approve_Replaced = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve_Replaced);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Approve_Replaced.StatusCode);
            NodeIdResult? nodeIdResult_Third = Core.Convert.ToDiGi<NodeIdResult>(await httpResponseMessage_Approve_Replaced.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeIdResult_Third);
            Guid nodeId_Third = nodeIdResult_Third!.NodeId;

            // The machine that was not named keeps its active owner grant and is not revoked.
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node_access WHERE node_id = '{nodeId_Second}' AND role = 1 AND accepted_at IS NOT NULL AND revoked_at IS NULL"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId_Second}' AND revoked_at IS NULL"));

            // A fourth machine approved without a replacement is the control: nothing moves.
            using ECDsa eCDsa_Fourth = NewNodeKey();
            NodePairingRequest nodePairingRequest_Fourth = new("Mini", null, null, null, PublicKeyOf(eCDsa_Fourth), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Fourth = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest_Fourth) };
            using HttpResponseMessage httpResponseMessage_Fourth = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Fourth);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Fourth.StatusCode);
            NodePairingResult? nodePairingResult_Fourth = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Fourth.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult_Fourth);

            NodePairingApproveRequest nodePairingApproveRequest = new(nodePairingResult_Fourth!.UserCode, null, null);
            using HttpRequestMessage httpRequestMessage_Approve = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
            httpRequestMessage_Approve.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Approve = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Approve.StatusCode);
            NodeIdResult? nodeIdResult_Fourth = Core.Convert.ToDiGi<NodeIdResult>(await httpResponseMessage_Approve.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeIdResult_Fourth);
            Guid nodeId_Fourth = nodeIdResult_Fourth!.NodeId;

            Guid[] nodeIds_Kept = [nodeId_Second, nodeId_Third, nodeId_Fourth];
            foreach (Guid nodeId_Kept in nodeIds_Kept)
            {
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node_access WHERE node_id = '{nodeId_Kept}' AND role = 1 AND accepted_at IS NOT NULL AND revoked_at IS NULL"));
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId_Kept}' AND revoked_at IS NULL"));
            }
        }

        /// <summary>
        /// Proves the kill switch of D36 on the pairing routes: with <c>Node.json</c> switched off, the approval page and the approval answer 503 <c>NodeServiceDisabled</c>, while the poll of a pairing already started is never refused with 503 - a machine keeps its identity while the service is off - and answers <c>authorization_pending</c> because the pairing was never approved.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingController_KillSwitch()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;
            using ECDsa eCDsa = NewNodeKey();

            // The pairing starts while the service is on; it stays unapproved on purpose.
            NodePairingRequest nodePairingRequest = new("Laptop", null, null, null, PublicKeyOf(eCDsa), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Start = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
            using HttpResponseMessage httpResponseMessage_Start = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Start);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Start.StatusCode);
            NodePairingResult? nodePairingResult = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Start.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult);
            string? userCode_Text = nodePairingResult!.UserCode;
            Assert.False(string.IsNullOrWhiteSpace(userCode_Text));
            string userCode = userCode_Text!;
            string? deviceCode_Text = nodePairingResult.DeviceCode;
            Assert.False(string.IsNullOrWhiteSpace(deviceCode_Text));
            string deviceCode = deviceCode_Text!;

            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, "Node.json");
            try
            {
                // The touch past now forces NodeServiceState to read the file again at once.
                await File.WriteAllTextAsync(path, "{ \"Enabled\": false }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

                using HttpRequestMessage httpRequestMessage_Lookup = new(HttpMethod.Get, $"node/user/pairings?userCode={userCode}");
                httpRequestMessage_Lookup.Headers.Authorization = new("Bearer", token);
                using HttpResponseMessage httpResponseMessage_Lookup = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Lookup);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, httpResponseMessage_Lookup.StatusCode);
                NodeErrorResult? nodeErrorResult_Lookup = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Lookup.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NodeServiceDisabled, nodeErrorResult_Lookup!.Code);

                NodePairingApproveRequest nodePairingApproveRequest = new(userCode, null, null);
                using HttpRequestMessage httpRequestMessage_Approve = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
                httpRequestMessage_Approve.Headers.Authorization = new("Bearer", token);
                using HttpResponseMessage httpResponseMessage_Approve = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, httpResponseMessage_Approve.StatusCode);
                NodeErrorResult? nodeErrorResult_Approve = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Approve.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NodeServiceDisabled, nodeErrorResult_Approve!.Code);

                // The correctly signed poll of the pairing already started is not refused with 503.
                NodePairingTokenRequest nodePairingTokenRequest = new(deviceCode, SignatureOf(eCDsa, DiGi.Node.Query.PairingSignatureBytes(deviceCode)));
                using HttpRequestMessage httpRequestMessage_Poll = new(HttpMethod.Post, "node/pairings/token") { Content = Json(nodePairingTokenRequest) };
                using HttpResponseMessage httpResponseMessage_Poll = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Poll);
                Assert.NotEqual(HttpStatusCode.ServiceUnavailable, httpResponseMessage_Poll.StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_Poll.StatusCode);
                NodeErrorResult? nodeErrorResult_Poll = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Poll.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.AuthorizationPending, nodeErrorResult_Poll!.Code);
            }
            finally
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true }");
            }
        }

        /// <summary>
        /// Proves that a body of the node protocol cannot choose what is built from it (D1, 07 T9): a type named by the sender is replaced by the declared one, a value of the wrong kind is refused instead of failing while it is read, and a control character in any text is refused.
        /// </summary>
        [Fact]
        public void NodeRequestJsonObject_RefusesWhatTheContractDoesNotDeclare()
        {
            JsonObject jsonObject = (JsonObject)JsonNode.Parse("{\"MachineName\":\"Laptop\",\"Hardware\":{\"_type\":\"DiGi.Node.Classes.NodeConsent,DiGi.Node\",\"MemoryMiB\":8}}")!;
            JsonObject? jsonObject_Request = Query.RequestJsonObject(jsonObject, typeof(NodePairingRequest));
            Assert.NotNull(jsonObject_Request);
            Assert.Equal(8, new NodePairingRequest(jsonObject_Request).Hardware!.MemoryMiB);

            string[] texts =
            [
                "{\"Hardware\":5}",
                "{\"Hardware\":{\"Gpus\":5}}",
                "{\"Hardware\":{\"MemoryMiB\":\"many\"}}",
                "{\"OsVersion\":\"a\\u0000b\"}",
                "{\"Hardware\":{\"OsVersion\":\"a\\u0000b\"}}",
                "{\"MachineName\":\"a\",\"MachineName\":\"b\"}",
            ];

            foreach (string text in texts)
            {
                Assert.Null(Query.RequestJsonObject((JsonObject)JsonNode.Parse(text)!, typeof(NodePairingRequest)));
            }

            Assert.Null(Query.RequestJsonObject((JsonObject)JsonNode.Parse("{\"NodeId\":\"abc\"}")!, typeof(NodeSessionRequest)));
        }

        /// <summary>
        /// Proves that the ten minutes of a pairing are the time to approve it (04 §2.1 rule 4): a pairing approved in time still answers its machine id when the first poll comes after the expiry.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingController_ApprovedPairingAnswersAfterTheExpiry()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;
            using ECDsa eCDsa = NewNodeKey();

            NodePairingRequest nodePairingRequest = new("Laptop", null, null, null, PublicKeyOf(eCDsa), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Start = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
            using HttpResponseMessage httpResponseMessage_Start = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Start);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Start.StatusCode);
            NodePairingResult? nodePairingResult = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Start.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult);
            string deviceCode = nodePairingResult!.DeviceCode!;

            NodePairingApproveRequest nodePairingApproveRequest = new(nodePairingResult.UserCode, null, null);
            using HttpRequestMessage httpRequestMessage_Approve = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
            httpRequestMessage_Approve.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Approve = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Approve.StatusCode);

            await ExecuteAsync(npgsqlConnection, "UPDATE node.pairing SET expires_at = now() - interval '1 minute'");

            NodePairingTokenRequest nodePairingTokenRequest = new(deviceCode, SignatureOf(eCDsa, DiGi.Node.Query.PairingSignatureBytes(deviceCode)));
            using HttpRequestMessage httpRequestMessage_Poll = new(HttpMethod.Post, "node/pairings/token") { Content = Json(nodePairingTokenRequest) };
            using HttpResponseMessage httpResponseMessage_Poll = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Poll);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Poll.StatusCode);
        }

        /// <summary>
        /// Creates the P-256 key pair a test machine registers and signs with.
        /// </summary>
        /// <returns>The key, which the caller holds in a using block.</returns>
        private static ECDsa NewNodeKey()
        {
            return ECDsa.Create(ECCurve.NamedCurves.nistP256);
        }

        /// <summary>
        /// Exports the public half of a test machine key in the Base64 SubjectPublicKeyInfo form the routes take.
        /// </summary>
        /// <param name="eCDsa">The key of the machine.</param>
        /// <returns>The public key as the routes expect it.</returns>
        private static string PublicKeyOf(ECDsa eCDsa)
        {
            return System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo());
        }

        /// <summary>
        /// Signs the text of a signed route the way <c>DiGi.Node.Query.IsNodeSignatureValid</c> verifies it: ECDSA P-256 over SHA-256, IEEE P1363 fixed-field encoding, Base64.
        /// </summary>
        /// <param name="eCDsa">The key that signs.</param>
        /// <param name="bytes">The bytes the route hashes, as its purpose helper builds them.</param>
        /// <returns>The signature as the routes expect it.</returns>
        private static string SignatureOf(ECDsa eCDsa, byte[]? bytes)
        {
            return System.Convert.ToBase64String(eCDsa.SignData(bytes!, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }

        /// <summary>
        /// Serializes a request of a route to the JSON body the routes read.
        /// </summary>
        /// <param name="serializableObject">The request.</param>
        /// <returns>The body with its media type.</returns>
        private static StringContent Json(DiGi.Core.Interfaces.ISerializableObject? serializableObject)
        {
            return new StringContent(Core.Convert.ToSystem_String(serializableObject) ?? string.Empty, System.Text.Encoding.UTF8, "application/json");
        }

        /// <summary>
        /// Pairs a machine end to end the way the tray and the approval page do: the pairing starts with the public key of the given key and its user code is approved with a fresh session of the account. Every step must answer 200.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="nodeUser">The account that owns the machine.</param>
        /// <param name="machineName">The machine name the tray reports.</param>
        /// <param name="eCDsa">The key the machine registers.</param>
        /// <returns>The id of the new machine.</returns>
        private static async Task<Guid> PairMachineAsync(NodeWebAPIHost nodeWebAPIHost, NodeUser nodeUser, string machineName, ECDsa eCDsa)
        {
            NodePairingRequest nodePairingRequest = new(machineName, null, null, null, PublicKeyOf(eCDsa), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Pairing = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
            using HttpResponseMessage httpResponseMessage_Pairing = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Pairing);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Pairing.StatusCode);
            NodePairingResult? nodePairingResult = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Pairing.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult);

            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;
            NodePairingApproveRequest nodePairingApproveRequest = new(nodePairingResult!.UserCode, null, null);
            using HttpRequestMessage httpRequestMessage_Approve = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
            httpRequestMessage_Approve.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_Approve = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Approve.StatusCode);
            NodeIdResult? nodeIdResult = Core.Convert.ToDiGi<NodeIdResult>(await httpResponseMessage_Approve.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeIdResult);
            return nodeIdResult!.NodeId;
        }
    }
}
