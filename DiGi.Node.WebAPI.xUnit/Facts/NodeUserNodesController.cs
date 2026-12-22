using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Net;
using System.Net.Http;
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
    }
}
