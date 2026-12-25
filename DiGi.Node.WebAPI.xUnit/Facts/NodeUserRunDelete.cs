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
        /// Proves <c>DELETE node/user/jobs?id=</c> and <c>DELETE node/user/workflows?id=</c> (05 §5, D95): only the user's own session deletes, never a token or the assistant; another account finds nothing; a run that has not ended is refused; and of a deleted run nothing is left, while the uploaded input stays.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserRunDelete_OnlyTheOwnersEndedRuns()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Other = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            string token_Run = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRun);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "DeleteFact", "1.0.0", null, null, null, null);
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}", "{\"_type\":\"A.B\",\"v\":1}");

            Task<HttpResponseMessage> DeleteAsync(string route, string? token_Caller, string? subject = null)
            {
                return SendUserAsync(nodeWebAPIHost, HttpMethod.Delete, route, token_Caller, null, subject);
            }

            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid workflowId;
            using (HttpResponseMessage httpResponseMessage = await StartWorkflowAsync(nodeWebAPIHost, token, sha256))
            {
                workflowId = (await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage)).Id;
            }

            await WaitForAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE workflow_id = '{workflowId}' AND status = 1", "2");
            string jobId_Workflow = (await ScalarAsync(npgsqlConnection, $"SELECT id FROM node.job WHERE workflow_id = '{workflowId}' LIMIT 1"))!;

            foreach ((string route, Guid id) in new[] { ("node/user/jobs", jobId), ("node/user/workflows", workflowId) })
            {
                string route_Id = $"{route}?id={id}";

                using (HttpResponseMessage httpResponseMessage = await DeleteAsync(route_Id, token_Run))
                {
                    Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
                }

                using (HttpResponseMessage httpResponseMessage = await DeleteAsync(route_Id, null))
                {
                    Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
                }

                await AssertRefusedAsync(HttpStatusCode.Forbidden, NodeErrorCode.NotForModels, DeleteAsync(route_Id, token, DiGi.Node.Constants.HeaderName.SubjectAssistant));
                await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, DeleteAsync(route, token));
                await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, DeleteAsync(route_Id, token_Other));
                await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, DeleteAsync(route_Id, token));
            }

            await AssertDoneAsync(SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId}/cancel", token));
            await AssertDoneAsync(SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/workflows/{workflowId}/cancel", token));
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, DeleteAsync($"node/user/jobs?id={jobId_Workflow}", token));

            await AssertDoneAsync(DeleteAsync($"node/user/jobs?id={jobId}", token));
            await AssertDoneAsync(DeleteAsync($"node/user/workflows?id={workflowId}", token));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, DeleteAsync($"node/user/jobs?id={jobId}", token));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, DeleteAsync($"node/user/workflows?id={workflowId}", token));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/workflows/{workflowId}", token));

            Assert.Equal("0,0,0,0", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', (SELECT count(*) FROM node.job), (SELECT count(*) FROM node.workflow), (SELECT count(*) FROM node.workflow_step), (SELECT count(*) FROM node.event WHERE job_id IS NOT NULL OR workflow_id IS NOT NULL))"));

            // The elements the server made went with the workflow; the file the user uploaded stays.
            Assert.Equal(sha256, await ScalarAsync(npgsqlConnection, $"SELECT string_agg(sha256, ',') FROM node.artifact_ref WHERE owner_user_id = {nodeUser.UserId}"));
        }
    }
}
