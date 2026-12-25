using DiGi.Node.Classes;
using DiGi.Node.Constants;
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
        /// Proves <c>POST node/user/estimates</c> (25 §3.2): the amount of a workflow and of a script, 404 for anything that is not the caller's, and that nothing is created; and that a workflow over a parameter has no trial (25 §3.3).
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserEstimatesController_Estimate()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Other = SessionOf(nodeWebAPIHost, nodeUser_Other);
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}", "{\"_type\":\"A.B\",\"v\":1}");
            string parametersJson = $"{{\"models\":\"{sha256}\"}}";
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "EstimateFact", "1.0.0", null, null, null, null);
            Guid packageId_Other = await InsertUserRoutePackageAsync(npgsqlConnection, "EstimateFactOther", "1.0.0", null, null, null, nodeUser_Other);

            Task<HttpResponseMessage> EstimateAsync(string token_Caller, Guid? packageId_Estimate, string? workflow, Guid? nodeId = null)
            {
                return SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/estimates", token_Caller, new NodeEstimateRequest(packageId_Estimate, workflow, workflow is null ? null : "1.0.0", workflow is null ? null : parametersJson, nodeId is null ? NodeJobTarget.OwnNodes : NodeJobTarget.Node, nodeId));
            }

            using (HttpResponseMessage httpResponseMessage = await EstimateAsync(token, null, "study"))
            {
                NodeRunEstimate nodeRunEstimate = await ReadAsync<NodeRunEstimate>(httpResponseMessage);
                Assert.Equal(2, nodeRunEstimate.ElementCount);
                Assert.Null(nodeRunEstimate.MinimumSeconds);
                Assert.Equal(0, nodeRunEstimate.MeasureCount);
            }

            using (HttpResponseMessage httpResponseMessage = await EstimateAsync(token, packageId, null))
            {
                Assert.Equal(1, (await ReadAsync<NodeRunEstimate>(httpResponseMessage)).ElementCount);
            }

            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, EstimateAsync(token_Other, null, "study"));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, EstimateAsync(token, packageId_Other, null));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, EstimateAsync(token, null, "foreign"));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, EstimateAsync(token, null, "study", Guid.NewGuid()));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, EstimateAsync(token, packageId, "study"));

            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/workflows", token, new NodeWorkflowCreateRequest("study", "1.0.0", parametersJson, NodeJobTarget.OwnNodes, null, Guid.NewGuid(), null, true)));

            Assert.Equal("0,0", await ScalarAsync(npgsqlConnection, "SELECT concat_ws(',', (SELECT count(*) FROM node.job), (SELECT count(*) FROM node.workflow))"));
        }

        /// <summary>
        /// Proves "Run again with more memory" (25 §2, D126): the details of a job that needed more say what it can be given, a limit above the signed upper end answers 400, and a limit within it starts a job with that limit.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_RerunWithMoreMemory()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "MemoryFact", "1.0.0", null, null, null, null);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET memory_max_mib = 1024, manifest = jsonb_set(manifest, '{{Limits,MemoryMaxMiB}}', '1024') WHERE id = '{packageId}'");
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)NodeJobStatus.Failed}, reason = {(int)NodeJobReason.MemoryLimit}, finished_at = now() WHERE id = '{jobId}'");

            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/jobs/{jobId}", token))
            {
                NodeMemoryRerun nodeMemoryRerun = (await ReadAsync<NodeJobDetailsResult>(httpResponseMessage)).MemoryRerun!;
                Assert.Equal(512, nodeMemoryRerun.MemoryMiB);
                Assert.True(nodeMemoryRerun.IsPossible);
            }

            Task<HttpResponseMessage> RerunAsync(int memoryLimitMiB)
            {
                return SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId}/rerun", token, new NodeJobRerunRequest(null, null, memoryLimitMiB));
            }

            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, RerunAsync(2048));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, RerunAsync(128));

            using HttpResponseMessage httpResponseMessage_Rerun = await RerunAsync(512);
            Assert.Equal(512, (await ReadAsync<NodeJob>(httpResponseMessage_Rerun)).MemoryLimitMiB);
        }
    }
}
