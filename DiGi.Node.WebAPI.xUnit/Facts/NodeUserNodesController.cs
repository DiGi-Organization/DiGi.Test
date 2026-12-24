using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves the removal of a machine on the web (04 §2.3): it answers 200, again on a repeat, a heartbeat held by the machine gets 401 at once, the job that names the machine ends <c>Canceled</c> and a job for any machine of the account keeps waiting.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserNodesController_Delete()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            (Guid nodeId_Other, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "DeleteFact", "1.0.0", null, null, null, null);

            // Held first, and the jobs written straight to the table, so nothing but the removal wakes the heartbeat.
            Task<(HttpStatusCode StatusCode, NodeHeartbeatResult? NodeHeartbeatResult)> task = await HoldHeartbeatAsync(nodeWebAPIHost, nodeId, sessionToken, null);
            Guid jobId_Named = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid jobId_Wider = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET target = {(int)NodeJobTarget.OwnNodes}, node_id = NULL WHERE id = '{jobId_Wider}'");

            for (int i = 0; i < 2; i++)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Delete, $"node/user/nodes?id={nodeId}", token);
                Assert.Equal(nodeId, (await ReadAsync<NodeIdResult>(httpResponseMessage)).NodeId);
            }

            Assert.Equal(HttpStatusCode.Unauthorized, (await task.WaitAsync(TimeSpan.FromSeconds(5))).StatusCode);
            using HttpResponseMessage httpResponseMessage_Heartbeat = await PostTextAsync(nodeWebAPIHost, "node/heartbeat?wait=0", sessionToken, "{}");
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Heartbeat.StatusCode);

            Assert.Equal($"12,{(int)NodeJobReason.NodeDeleted}", await OperatorJobAsync(npgsqlConnection, jobId_Named));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT status FROM node.job WHERE id = '{jobId_Wider}'"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId_Other}' AND revoked_at IS NULL"));
        }

        /// <summary>
        /// Proves the default machine (04 §6, D57): the account has one, choosing another clears the previous one, a job for any of the own machines gets its head start on the default one, and a machine of another account answers 404.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserNodesController_Default()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId_First, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            (Guid nodeId_Second, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            (Guid nodeId_Foreign, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            await AgeMachineAsync(npgsqlConnection, nodeId_First);
            await AgeMachineAsync(npgsqlConnection, nodeId_Second);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "DefaultFact", "1.0.0", null, null, null, null);

            Guid[] nodeIds = [nodeId_Second, nodeId_First, nodeId_Second];
            foreach (Guid nodeId in nodeIds)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/nodes/{nodeId}/default", token, new NodeDefaultRequest(true));
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                Assert.Equal(nodeId.ToString(), await ScalarAsync(npgsqlConnection, $"SELECT node_id FROM node.node_access WHERE user_id = {nodeUser.UserId} AND is_default AND revoked_at IS NULL"));
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node_access WHERE user_id = {nodeUser.UserId} AND is_default AND revoked_at IS NULL"));

                using HttpResponseMessage httpResponseMessage_Job = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.OwnNodes, null, "{}", Guid.NewGuid());
                NodeJob nodeJob = await ReadAsync<NodeJob>(httpResponseMessage_Job);
                Assert.Equal(nodeId.ToString(), await ScalarAsync(npgsqlConnection, $"SELECT preferred_node_id FROM node.job WHERE id = '{nodeJob.Id}'"));
            }

            using HttpResponseMessage httpResponseMessage_Foreign = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/nodes/{nodeId_Foreign}/default", token, new NodeDefaultRequest(true));
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Foreign.StatusCode);
            Assert.Equal(nodeId_Second.ToString(), await ScalarAsync(npgsqlConnection, $"SELECT node_id FROM node.node_access WHERE user_id = {nodeUser.UserId} AND is_default AND revoked_at IS NULL"));
        }

        /// <summary>
        /// Proves that clearing a dispute mark needs a fresh session (07 §6, D53): a session whose password was entered more than an hour ago, or never, answers 403 <c>SessionNotFresh</c>, no session 401 and a body that is not JSON 400, while a fresh session gets past all three. It runs without a database too.
        /// </summary>
        [Fact]
        public async Task NodeUserNodesController_ClearDispute_NeedsFreshSession()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();

            // A stop of the service left by another fact would answer 503 before the machine is looked for.
            if (nodeWebAPIHost.HasDatabase)
            {
                await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            }

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string route = $"node/user/nodes/{Guid.NewGuid()}/dispute/clear";

            DateTimeOffset?[] authenticatedAts = [DateTimeOffset.UtcNow.AddHours(-2), null];
            foreach (DateTimeOffset? authenticatedAt in authenticatedAts)
            {
                string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, authenticatedAt)!;
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, token);
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.SessionNotFresh, await NodeErrorCodeAsync(httpResponseMessage, HttpStatusCode.Forbidden));
            }

            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, null))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
            }

            using (HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, route))
            {
                httpRequestMessage.Headers.Authorization = new("Bearer", SessionOf(nodeWebAPIHost, nodeUser));
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage.StatusCode);
            }

            // Past the gates: what answers now is the database (no such machine), or its absence.
            using HttpResponseMessage httpResponseMessage_Fresh = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, SessionOf(nodeWebAPIHost, nodeUser));
            Assert.Equal(nodeWebAPIHost.HasDatabase ? HttpStatusCode.NotFound : HttpStatusCode.ServiceUnavailable, httpResponseMessage_Fresh.StatusCode);
        }

        /// <summary>
        /// Proves who may clear a dispute mark (07 §6): an owner and a co-owner do, the mark goes with its job and evidence, its time is kept and every owner is told once; a member and another account answer 404 and leave the mark, a stale session 403, and a machine without a mark answers 200 and tells nobody.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserNodesController_ClearDispute_OwnersOnly()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_CoOwner = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Member = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.node_access (id, node_id, user_id, email, role, accepted_at) VALUES ('{Guid.NewGuid()}', '{nodeId}', {nodeUser_CoOwner.UserId}, '{nodeUser_CoOwner.Email}', {(int)NodeAccessRole.Owner}, now())");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.node_access (id, node_id, user_id, email, role, accepted_at) VALUES ('{Guid.NewGuid()}', '{nodeId}', {nodeUser_Member.UserId}, '{nodeUser_Member.Email}', {(int)NodeAccessRole.Member}, now())");

            string route = $"node/user/nodes/{nodeId}/dispute/clear";
            await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());

            foreach (NodeUser nodeUser_Refused in new[] { nodeUser_Member, nodeUser_Other })
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, SessionOf(nodeWebAPIHost, nodeUser_Refused));
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotFound, await NodeErrorCodeAsync(httpResponseMessage, HttpStatusCode.NotFound));
            }

            string token_Stale = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow.AddHours(-2))!;
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, token_Stale))
            {
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.SessionNotFresh, await NodeErrorCodeAsync(httpResponseMessage, HttpStatusCode.Forbidden));
            }

            Assert.True(await IsDisputedAsync(npgsqlConnection, nodeId));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.NodeDisputeCleared}"));

            NodeUser[] nodeUsers = [nodeUser, nodeUser_CoOwner];
            foreach (NodeUser nodeUser_Clearing in nodeUsers)
            {
                await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, SessionOf(nodeWebAPIHost, nodeUser_Clearing));
                Assert.Equal(nodeId, (await ReadAsync<NodeIdResult>(httpResponseMessage)).NodeId);
                Assert.False(await IsDisputedAsync(npgsqlConnection, nodeId));
            }

            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT cardinality(disputed_history) FROM node.node WHERE id = '{nodeId}'"));
            foreach (NodeUser nodeUser_Told in nodeUsers)
            {
                Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.NodeDisputeCleared} AND recipient_user_id = {nodeUser_Told.UserId} AND actor = {(int)NodeEventActor.User} AND node_id = '{nodeId}'"));
            }

            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, SessionOf(nodeWebAPIHost, nodeUser)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            Assert.Equal("4", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.NodeDisputeCleared}"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET revoked_at = now() WHERE id = '{nodeId}'");
            using HttpResponseMessage httpResponseMessage_Removed = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, SessionOf(nodeWebAPIHost, nodeUser));
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Removed.StatusCode);
        }

        /// <summary>
        /// Proves the third mark within 30 days (07 §6): the owner answers 409 and the mark stays, also long after it was set, and the operator clears it; a mark the operator cleared counts as well, and marks older than 30 days before the current one do not.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserNodesController_ClearDispute_ThirdMarkIsForTheOperator()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string route = $"node/user/nodes/{nodeId}/dispute/clear";
            string route_Operator = $"node/admin/nodes/{nodeId}/dispute/clear";

            async Task<HttpStatusCode> ClearByOwnerAsync()
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, SessionOf(nodeWebAPIHost, nodeUser));
                return httpResponseMessage.StatusCode;
            }

            async Task ClearByOperatorAsync()
            {
                using HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, route_Operator, key, "The machine was repaired.");
                Assert.Equal((1, 0), await OperatorCountsAsync(httpResponseMessage));
            }

            // The first mark is cleared by the operator, the second by the owner; both count.
            await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());
            await ClearByOperatorAsync();
            await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());
            Assert.Equal(HttpStatusCode.OK, await ClearByOwnerAsync());

            await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());
            Assert.Equal(HttpStatusCode.Conflict, await ClearByOwnerAsync());
            Assert.True(await IsDisputedAsync(npgsqlConnection, nodeId));

            // Waiting does not help: the count is of the marks before this one, not before now.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET disputed_at = disputed_at - interval '40 days', disputed_history = ARRAY(SELECT t - interval '40 days' FROM unnest(disputed_history) AS t) WHERE id = '{nodeId}'");
            Assert.Equal(HttpStatusCode.Conflict, await ClearByOwnerAsync());
            await ClearByOperatorAsync();

            // The boundary: two earlier marks just inside 30 days keep the next one for the operator, just outside they do not.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET disputed_history = ARRAY[now() - interval '29 days 23 hours', now() - interval '29 days 23 hours'] WHERE id = '{nodeId}'");
            await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());
            Assert.Equal(HttpStatusCode.Conflict, await ClearByOwnerAsync());
            await ClearByOperatorAsync();

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET disputed_history = ARRAY[now() - interval '30 days 1 hour', now() - interval '30 days 1 hour'] WHERE id = '{nodeId}'");
            await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());
            Assert.Equal(HttpStatusCode.OK, await ClearByOwnerAsync());
            Assert.False(await IsDisputedAsync(npgsqlConnection, nodeId));

            // The times that no longer count are dropped with the clearing.
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT cardinality(disputed_history) FROM node.node WHERE id = '{nodeId}'"));
        }

        /// <summary>
        /// Reads whether a machine carries a dispute mark, its job or its evidence.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="nodeId">The machine.</param>
        /// <returns>True when any of the three is set.</returns>
        private static async Task<bool> IsDisputedAsync(NpgsqlConnection npgsqlConnection, Guid nodeId)
        {
            return await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND (disputed_at IS NOT NULL OR disputed_job_id IS NOT NULL OR disputed_evidence IS NOT NULL)") == "1";
        }
    }
}
