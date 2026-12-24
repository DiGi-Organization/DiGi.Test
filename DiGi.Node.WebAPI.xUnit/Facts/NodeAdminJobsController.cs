using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    // The job list of the operator (04, operator routes, D92).
    public partial class Facts
    {
        /// <summary>
        /// Proves the job list of the operator: jobs and workflows of every account with account, script, machine, state, times and error type, newest first; no input, result, progress text, log line, error message or workflow parameter is in the answer, also for a finished job that failed with an error; <c>state</c>, <c>nodeId</c> and <c>take</c> narrow the answer, and a state that is none answers 400.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminJobsController_Get_ListsWithoutContents()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            // Every text that must not reach the operator carries this word.
            const string secret = "SECRET";

            NodeUser nodeUser_1 = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_2 = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa_1 = NewNodeKey();
            using ECDsa eCDsa_2 = NewNodeKey();
            Guid nodeId_1 = await PairMachineAsync(nodeWebAPIHost, nodeUser_1, "Laptop", eCDsa_1);
            Guid nodeId_2 = await PairMachineAsync(nodeWebAPIHost, nodeUser_2, "Workstation", eCDsa_2);
            string sessionToken_1 = await SessionTokenAsync(nodeWebAPIHost, nodeId_1, eCDsa_1);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_1, 26100);
            Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.list");

            // A job that failed, with a text in every place a job can quote data.
            Guid jobId_Failed = await InsertTestJobAsync(npgsqlConnection, nodeUser_1, packageId, nodeId_1);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET input = '{{\"Value\":\"{secret}-input\"}}' WHERE id = '{jobId_Failed}'");
            NodeJobClaimResult nodeJobClaimResult_Failed = await ClaimAsync(nodeWebAPIHost, sessionToken_1);
            Assert.Equal(jobId_Failed, nodeJobClaimResult_Failed.JobId);
            using (HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Failed}/start", sessionToken_1, new NodeJobRequest(nodeJobClaimResult_Failed.ClaimId)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            using (HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Failed}/progress", sessionToken_1, new NodeJobProgressRequest(nodeJobClaimResult_Failed.ClaimId, 1, 1, 2, $"{secret}-progress", [$"{secret}-log"], null, 0, 25, 2048)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            using (HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Failed}/fail", sessionToken_1, new NodeJobFailRequest(nodeJobClaimResult_Failed.ClaimId, NodeJobReason.Crash, "SolarFactError", $"{secret}-message", $"{secret}-details", null, null)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            // A job that succeeded, with a result.
            Guid jobId_Succeeded = await InsertTestJobAsync(npgsqlConnection, nodeUser_1, packageId, nodeId_1);
            NodeJobClaimResult nodeJobClaimResult_Succeeded = await ClaimAsync(nodeWebAPIHost, sessionToken_1);
            Assert.Equal(jobId_Succeeded, nodeJobClaimResult_Succeeded.JobId);
            using (HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Succeeded}/complete", sessionToken_1, new NodeJobCompleteRequest(nodeJobClaimResult_Succeeded.ClaimId, $"{{\"Value\":\"{secret}-result\"}}", null, null)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            // A waiting job of another account on another machine, and a workflow of the first.
            Guid jobId_Queued = await InsertTestJobAsync(npgsqlConnection, nodeUser_2, packageId, nodeId_2);
            Guid workflowId = Guid.NewGuid();
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.workflow (id, owner_user_id, owner_email, definition_hash, definition, parameters, target, node_id, status, created_by) VALUES ('{workflowId}', {nodeUser_1.UserId}, '{nodeUser_1.Email}', 'hash', '{{\"Name\":\"Roof variants\",\"Version\":\"1.0.0\"}}', '{{\"Value\":\"{secret}-parameter\"}}', 1, '{nodeId_1}', {(int)NodeWorkflowStatus.Running}, 1)");

            (NodeAdminJobsResult nodeAdminJobsResult, string text) = await NodeAdminJobsAsync(nodeWebAPIHost, key, string.Empty);
            Assert.DoesNotContain(secret, text);
            Assert.Equal([jobId_Queued, jobId_Succeeded, jobId_Failed], nodeAdminJobsResult.NodeAdminJobs!.Select(x => x.Id));

            NodeAdminJob nodeAdminJob = nodeAdminJobsResult.NodeAdminJobs![2];
            Assert.Equal(nodeUser_1.UserId, nodeAdminJob.UserId);
            Assert.Equal(nodeUser_1.Email, nodeAdminJob.Email);
            Assert.Equal("operator.fact.list", nodeAdminJob.PackageName);
            Assert.Equal("1.0.0", nodeAdminJob.PackageVersion);
            Assert.Equal(nodeId_1, nodeAdminJob.NodeId);
            Assert.Equal("Studio", nodeAdminJob.MachineName);
            Assert.Equal(NodeJobStatus.Failed, nodeAdminJob.Status);
            Assert.Equal(NodeJobReason.Crash, nodeAdminJob.Reason);
            Assert.Equal("SolarFactError", nodeAdminJob.ErrorType);
            Assert.NotNull(nodeAdminJob.CreatedAt);
            Assert.NotNull(nodeAdminJob.ClaimedAt);
            Assert.NotNull(nodeAdminJob.StartedAt);
            Assert.NotNull(nodeAdminJob.FinishedAt);

            NodeAdminWorkflow nodeAdminWorkflow = Assert.Single(nodeAdminJobsResult.NodeAdminWorkflows!);
            Assert.Equal(workflowId, nodeAdminWorkflow.Id);
            Assert.Equal(nodeUser_1.Email, nodeAdminWorkflow.Email);
            Assert.Equal("Roof variants", nodeAdminWorkflow.Name);
            Assert.Equal("1.0.0", nodeAdminWorkflow.Version);
            Assert.Equal("Studio", nodeAdminWorkflow.MachineName);
            Assert.Equal(NodeWorkflowStatus.Running, nodeAdminWorkflow.Status);

            (NodeAdminJobsResult nodeAdminJobsResult_Failed, _) = await NodeAdminJobsAsync(nodeWebAPIHost, key, $"?state={(int)NodeJobStatus.Failed}");
            Assert.Equal(jobId_Failed, Assert.Single(nodeAdminJobsResult_Failed.NodeAdminJobs!).Id);
            Assert.Empty(nodeAdminJobsResult_Failed.NodeAdminWorkflows ?? []);

            (NodeAdminJobsResult nodeAdminJobsResult_Running, _) = await NodeAdminJobsAsync(nodeWebAPIHost, key, $"?state={(int)NodeJobStatus.Running}");
            Assert.Empty(nodeAdminJobsResult_Running.NodeAdminJobs ?? []);
            Assert.Equal(workflowId, Assert.Single(nodeAdminJobsResult_Running.NodeAdminWorkflows!).Id);

            // Queued is a state only a job has.
            (NodeAdminJobsResult nodeAdminJobsResult_Queued, _) = await NodeAdminJobsAsync(nodeWebAPIHost, key, $"?state={(int)NodeJobStatus.Queued}");
            Assert.Equal(jobId_Queued, Assert.Single(nodeAdminJobsResult_Queued.NodeAdminJobs!).Id);
            Assert.Empty(nodeAdminJobsResult_Queued.NodeAdminWorkflows ?? []);

            (NodeAdminJobsResult nodeAdminJobsResult_Node, _) = await NodeAdminJobsAsync(nodeWebAPIHost, key, $"?nodeId={nodeId_2}");
            Assert.Equal(jobId_Queued, Assert.Single(nodeAdminJobsResult_Node.NodeAdminJobs!).Id);
            Assert.Empty(nodeAdminJobsResult_Node.NodeAdminWorkflows ?? []);

            (NodeAdminJobsResult nodeAdminJobsResult_Take, _) = await NodeAdminJobsAsync(nodeWebAPIHost, key, "?take=1");
            Assert.Equal(jobId_Queued, Assert.Single(nodeAdminJobsResult_Take.NodeAdminJobs!).Id);

            foreach (string query in new[] { "?state=0", "?state=99" })
            {
                using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, $"node/admin/jobs{query}", key, null);
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage.StatusCode);
            }
        }

        /// <summary>
        /// Reads the job list of the operator, which must answer 200.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="key">The operator key.</param>
        /// <param name="query">The query of the route with its question mark, or an empty text.</param>
        /// <returns>The result and the text of the answer.</returns>
        private static async Task<(NodeAdminJobsResult NodeAdminJobsResult, string Text)> NodeAdminJobsAsync(NodeWebAPIHost nodeWebAPIHost, string key, string query)
        {
            using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, $"node/admin/jobs{query}", key, null);
            string text = await httpResponseMessage.Content.ReadAsStringAsync();
            Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.OK, $"{(int)httpResponseMessage.StatusCode}: {text}");

            NodeAdminJobsResult? result = Core.Convert.ToDiGi<NodeAdminJobsResult>(text)?.FirstOrDefault();
            Assert.NotNull(result);
            return (result!, text);
        }
    }
}
