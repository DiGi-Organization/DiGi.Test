using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        /// Proves that every operator route that changes or lists something (stop, resume, stop of one package, disconnection of an account, publishing of a package, the machine list, the job list, the package list, the clearing of a dispute, the withdrawal of a package) answers 401 to everything but the exact operator key, and that the 401 comes before anything happens: a configuration that is off or has a blank key denies even the key it would hold, a request without the header, with another key, with the key in another case, with a user session (fresh too), a personal access token, a machine session or a job token is denied, and a denied request changes nothing in the database. The exact key passes the gate: the same routes then answer 400 to a body that holds no reason or no package, and the three lists answer 200 (503 without a database).
        /// <para>The denials need no database. The proof that nothing changed and the machine session run when the test database of D12 is configured (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminRoutes_KeyGate()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            const string body_Reason = "{\"Reason\":\"The fact calls the route.\"}";
            const string body_Package = "{\"Signature\":{\"Algorithm\":1,\"KeyId\":\"release\",\"Value\":\"AA==\"},\"Content\":\"AA==\"}";

            List<(string Name, string Route, string? Body)> routes =
            [
                ("stop", "node/admin/stop", body_Reason),
                ("resume", "node/admin/resume", body_Reason),
                ("package stop", $"node/admin/packages/{Guid.NewGuid()}/stop", body_Reason),
                ("disconnect", "node/admin/accounts/1/disconnect", body_Reason),
                ("publish", "node/admin/packages", body_Package),
                ("machines", "node/admin/nodes", null),
                ("jobs", "node/admin/jobs", null),
                ("packages", "node/admin/packages", null),
                ("dispute clear", $"node/admin/nodes/{Guid.NewGuid()}/dispute/clear", body_Reason),
                ("package disable", $"node/admin/packages/{Guid.NewGuid()}/disable", body_Reason),
            ];

            await using (NodeWebAPIHost nodeWebAPIHost_Off = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(false, key)))
            {
                foreach ((string name, string route, string? body) in routes)
                {
                    using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost_Off, route, key, body);
                    Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized, $"{name} with a configuration that is off: {(int)httpResponseMessage.StatusCode}");
                }
            }

            await using (NodeWebAPIHost nodeWebAPIHost_Blank = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, string.Empty)))
            {
                foreach ((string name, string route, string? body) in routes)
                {
                    foreach (string? key_Sent in new string?[] { null, string.Empty, " " })
                    {
                        using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost_Blank, route, key_Sent, body);
                        Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized, $"{name} with a blank configured key and {(key_Sent is null ? "no header" : "a blank key")}: {(int)httpResponseMessage.StatusCode}");
                    }
                }
            }

            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();

            // Without the key a body is not even read: one that is broken answers 401 and not 400. With it the body counts.
            foreach ((string name, string route, _) in routes.Where(x => x.Body is not null).Append(("settings", "node/admin/settings", body_Reason)))
            {
                using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, route, "wrong", "{");
                Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized, $"{name} with a broken body and a wrong key: {(int)httpResponseMessage.StatusCode}");
                using HttpResponseMessage httpResponseMessage_Key = await SendOperatorAsync(nodeWebAPIHost, route, key, "{");
                Assert.True(httpResponseMessage_Key.StatusCode == HttpStatusCode.BadRequest, $"{name} with a broken body and the key: {(int)httpResponseMessage_Key.StatusCode}");
            }

            // The machine, the package and the job that the denied requests must leave alone.
            NpgsqlConnection? npgsqlConnection = null;
            Guid jobId = Guid.Empty;
            string? sessionToken_Node = null;
            try
            {
                if (nodeWebAPIHost.HasDatabase)
                {
                    npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
                    Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
                    sessionToken_Node = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
                    await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_Node, 26100);
                    Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.gate");
                    jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
                    Assert.Equal(jobId, (await ClaimAsync(nodeWebAPIHost, sessionToken_Node)).JobId);
                }

                List<(string Name, string? Key, string? Token)> requests =
                [
                    ("no header", null, null),
                    ("another key", key + "x", null),
                    ("the key in upper case", key.ToUpperInvariant(), null),
                    ("a fresh user session", null, SessionOf(nodeWebAPIHost, nodeUser)),
                    ("a fresh user session and another key", "wrong", SessionOf(nodeWebAPIHost, nodeUser)),
                    ("a personal access token", null, nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead)),
                    ("a job token", null, "digi_job_" + Guid.NewGuid().ToString("N")),
                    ("a machine session", null, sessionToken_Node),
                ];

                foreach ((string name, string route, string? body) in routes)
                {
                    foreach ((string name_Request, string? key_Sent, string? token) in requests)
                    {
                        if (token is null && name_Request == "a machine session")
                        {
                            continue;
                        }

                        using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, route, key_Sent, body, token);
                        Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized, $"{name} with {name_Request}: {(int)httpResponseMessage.StatusCode}");
                    }
                }

                // The exact key passes the gate, so a body without a reason or a package is a 400 and not a 401, and a list is read.
                foreach ((string name, string route, string? body) in routes)
                {
                    HttpStatusCode httpStatusCode = body is not null ? HttpStatusCode.BadRequest : nodeWebAPIHost.HasDatabase ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable;
                    using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, route, key, body is null ? null : "{}");
                    Assert.True(httpResponseMessage.StatusCode == httpStatusCode, $"{name} with the key: {(int)httpResponseMessage.StatusCode}");
                }

                if (npgsqlConnection is not null)
                {
                    // None of the denials changed anything: nothing is stopped and the job is still held.
                    Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.service_stop"));
                    Assert.Equal("2,0", await OperatorJobAsync(npgsqlConnection, jobId));
                    Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.node WHERE revoked_at IS NULL"));
                    Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.package WHERE disabled_at IS NOT NULL"));
                }
            }
            finally
            {
                if (npgsqlConnection is not null)
                {
                    await npgsqlConnection.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// Sends one request to an operator route with the operator key in the header <c>key</c>: a POST with a JSON body, or a GET without one.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="route">The route.</param>
        /// <param name="key">The operator key, or null for no header.</param>
        /// <param name="body">The JSON text of the body, or null for a GET.</param>
        /// <param name="token">A <c>Bearer</c> credential to send as well, or null for none.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> SendOperatorAsync(NodeWebAPIHost nodeWebAPIHost, string route, string? key, string? body, string? token = null)
        {
            using HttpRequestMessage httpRequestMessage = new(body is null ? HttpMethod.Get : HttpMethod.Post, route) { Content = body is null ? null : new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            if (key is not null)
            {
                httpRequestMessage.Headers.Add("key", key);
            }

            if (token is not null)
            {
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
            }

            return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
        }

        /// <summary>
        /// Sends the body of a reason to an operator route with the right key.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="route">The route.</param>
        /// <param name="key">The operator key.</param>
        /// <param name="reason">The reason the operator gives.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> SendOperatorReasonAsync(NodeWebAPIHost nodeWebAPIHost, string route, string key, string reason)
        {
            return await SendOperatorAsync(nodeWebAPIHost, route, key, new System.Text.Json.Nodes.JsonObject { ["Reason"] = reason }.ToJsonString());
        }

        /// <summary>
        /// Reads the count of jobs of an answer of an operator route, which must have answered 200.
        /// </summary>
        /// <param name="httpResponseMessage">The answer.</param>
        /// <returns>The numbers of machines and jobs the action changed.</returns>
        private static async Task<(int NodeCount, int JobCount)> OperatorCountsAsync(HttpResponseMessage httpResponseMessage)
        {
            string text = await httpResponseMessage.Content.ReadAsStringAsync();
            Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.OK, $"{(int)httpResponseMessage.StatusCode}: {text}");
            NodeAdminActionResult? nodeAdminActionResult = Core.Convert.ToDiGi<NodeAdminActionResult>(text)?.FirstOrDefault();
            Assert.NotNull(nodeAdminActionResult);
            return (nodeAdminActionResult!.NodeCount, nodeAdminActionResult.JobCount);
        }

        /// <summary>
        /// Reads the status and the reason of a job as the database holds them.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="jobId">The job.</param>
        /// <returns>The status number, a comma and the reason number.</returns>
        private static async Task<string?> OperatorJobAsync(NpgsqlConnection npgsqlConnection, Guid jobId)
        {
            return await ScalarAsync(npgsqlConnection, $"SELECT status || ',' || reason FROM node.job WHERE id = '{jobId}'");
        }

        /// <summary>
        /// Adds a system package with its own name, so a fact can keep several apart, and its job can be claimed (a task that asks for nothing special).
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="name">The name of the package.</param>
        /// <returns>The id of the package.</returns>
        private static async Task<Guid> InsertOperatorPackageAsync(NpgsqlConnection npgsqlConnection, string name)
        {
            Guid packageId = Guid.NewGuid();
            byte[] content = packageId.ToByteArray();
            PackageManifest packageManifest = new(name, "1.0.0", PackageTrust.System, PackageKind.Task, 1, null, null, null, null, NodeSandboxMode.Undefined, null, null, null, null, null, new PackageLimits(null, 256, null, null));
            DiGi.Node.PostgreSQL.Enums.NodeInsertOutcome nodeInsertOutcome = await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(
                npgsqlConnection,
                packageId,
                packageManifest,
                System.Convert.ToHexStringLower(SHA256.HashData(content)),
                [1],
                NodeSignatureAlgorithm.EcdsaP256Sha256,
                content,
                null,
                null,
                NodePackageCreator.Pipeline,
                null,
                null);
            Assert.Equal(DiGi.Node.PostgreSQL.Enums.NodeInsertOutcome.Inserted, nodeInsertOutcome);
            return packageId;
        }

        /// <summary>
        /// Sends a heartbeat of a machine that is held for up to 10 seconds, and waits until the server holds it.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="nodeId">The machine.</param>
        /// <param name="sessionToken">The session token of the machine.</param>
        /// <param name="nodeHeldJobs">The jobs the machine lists as held, or null.</param>
        /// <returns>The task of the held request; it ends with the status and the answer.</returns>
        private static async Task<Task<(HttpStatusCode StatusCode, NodeHeartbeatResult? NodeHeartbeatResult)>> HoldHeartbeatAsync(NodeWebAPIHost nodeWebAPIHost, Guid nodeId, string sessionToken, NodeHeldJob[]? nodeHeldJobs)
        {
            Task<(HttpStatusCode, NodeHeartbeatResult?)> task = SendHeldAsync();

            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!nodeWebAPIHost.HeartbeatSignal.IsHeld(nodeId) && !task.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(20);
            }

            Assert.True(nodeWebAPIHost.HeartbeatSignal.IsHeld(nodeId) && !task.IsCompleted, "The heartbeat was not held.");
            return task;

            async Task<(HttpStatusCode, NodeHeartbeatResult?)> SendHeldAsync()
            {
                NodeHeartbeatRequest nodeHeartbeatRequest = new("0.1.0", null, null, null, null, null, NodeState.Idle, NodeBusyReason.Undefined, true, nodeHeldJobs, null, null, null, null, null, null, null, null, null);
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=10") { Content = Json(nodeHeartbeatRequest) };
                httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                string text = await httpResponseMessage.Content.ReadAsStringAsync();
                return (httpResponseMessage.StatusCode, httpResponseMessage.StatusCode == HttpStatusCode.OK ? Core.Convert.ToDiGi<NodeHeartbeatResult>(text)?.FirstOrDefault() : null);
            }
        }
    }
}
