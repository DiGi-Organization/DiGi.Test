using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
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
        /// Proves the disconnection of an account at its route (04 §5.2, D104): the waiting and running jobs of the account - also one that waits on somebody else's machine - are <c>Canceled</c> with the reason <c>StoppedByOperator</c> in one step and a late result of the running one is refused; its held heartbeat is answered within 3 seconds with the cancel; the machines it alone owns are revoked and answer 401 at their next request, while a machine it shares with a co-owner stays with that owner and the grant it only held as a member ends; the other account's machine, its running job and its waiting job are untouched and the job completes; nothing is deleted (machines, jobs and packages are all still rows); the account gets one event of severity <c>Security</c> with the numbers 3 machines and 3 jobs and the other account none; an unknown account answers 404, an unreadable user directory 503, and a repeat answers 200 with zero counts.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminAccountsController_Disconnect_LeavesOtherAccountsRunning()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser_A = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_B = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa_A1 = NewNodeKey();
            using ECDsa eCDsa_A2 = NewNodeKey();
            using ECDsa eCDsa_B1 = NewNodeKey();
            using ECDsa eCDsa_Shared = NewNodeKey();
            Guid nodeId_A1 = await PairMachineAsync(nodeWebAPIHost, nodeUser_A, "Laptop of A", eCDsa_A1);
            Guid nodeId_A2 = await PairMachineAsync(nodeWebAPIHost, nodeUser_A, "Studio of A", eCDsa_A2);
            Guid nodeId_B1 = await PairMachineAsync(nodeWebAPIHost, nodeUser_B, "Laptop of B", eCDsa_B1);
            Guid nodeId_Shared = await PairMachineAsync(nodeWebAPIHost, nodeUser_B, "Shared", eCDsa_Shared);
            string sessionToken_A1 = await SessionTokenAsync(nodeWebAPIHost, nodeId_A1, eCDsa_A1);
            string sessionToken_A2 = await SessionTokenAsync(nodeWebAPIHost, nodeId_A2, eCDsa_A2);
            string sessionToken_B1 = await SessionTokenAsync(nodeWebAPIHost, nodeId_B1, eCDsa_B1);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_A1, 26100);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_B1, 26100);

            // A owns "Shared" together with B, and has a grant of a member on the machine of B (sharing has no route yet, so the rows are written).
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.node_access (id, node_id, user_id, email, role, accepted_at) VALUES (gen_random_uuid(), '{nodeId_Shared}', {nodeUser_A.UserId}, '{nodeUser_A.Email}', 1, now()), (gen_random_uuid(), '{nodeId_B1}', {nodeUser_A.UserId}, '{nodeUser_A.Email}', 2, now());");

            Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.account");
            Guid jobId_Running = await InsertTestJobAsync(npgsqlConnection, nodeUser_A, packageId, nodeId_A1);
            NodeJobClaimResult nodeJobClaimResult_A = await ClaimAsync(nodeWebAPIHost, sessionToken_A1);
            Assert.Equal(jobId_Running, nodeJobClaimResult_A.JobId);
            using (HttpResponseMessage httpResponseMessage_Start = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Running}/start", sessionToken_A1, new NodeJobRequest(nodeJobClaimResult_A.ClaimId)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Start.StatusCode);
            }

            Guid jobId_Other = await InsertTestJobAsync(npgsqlConnection, nodeUser_B, packageId, nodeId_B1);
            NodeJobClaimResult nodeJobClaimResult_B = await ClaimAsync(nodeWebAPIHost, sessionToken_B1);
            Assert.Equal(jobId_Other, nodeJobClaimResult_B.JobId);

            Guid jobId_Waiting = await InsertTestJobAsync(npgsqlConnection, nodeUser_A, packageId, nodeId_A2);
            Guid jobId_OnOther = await InsertTestJobAsync(npgsqlConnection, nodeUser_A, packageId, nodeId_B1);
            Guid jobId_OtherWaiting = await InsertTestJobAsync(npgsqlConnection, nodeUser_B, packageId, nodeId_Shared);

            string countJobs = "SELECT count(*) FROM node.job";
            string countNodes = "SELECT count(*) FROM node.node";
            string countPackages = "SELECT count(*) FROM node.package";
            Assert.Equal("5", await ScalarAsync(npgsqlConnection, countJobs));
            Assert.Equal("4", await ScalarAsync(npgsqlConnection, countNodes));

            // An account that does not exist, a directory that cannot be read and a missing reason change nothing.
            using (HttpResponseMessage httpResponseMessage_Unknown = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/accounts/{nodeUser_B.UserId + 1000}/disconnect", key, "No such account."))
            {
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotFound, await NodeErrorCodeAsync(httpResponseMessage_Unknown, HttpStatusCode.NotFound));
            }

            nodeWebAPIHost.UserDirectory.IsUnreadable = true;
            try
            {
                using HttpResponseMessage httpResponseMessage_Unreadable = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/accounts/{nodeUser_A.UserId}/disconnect", key, "The accounts are unreadable.");
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.DatabaseUnavailable, await NodeErrorCodeAsync(httpResponseMessage_Unreadable, HttpStatusCode.ServiceUnavailable));
            }
            finally
            {
                nodeWebAPIHost.UserDirectory.IsUnreadable = false;
            }

            using (HttpResponseMessage httpResponseMessage_NoReason = await SendOperatorAsync(nodeWebAPIHost, $"node/admin/accounts/{nodeUser_A.UserId}/disconnect", key, "{}"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_NoReason.StatusCode);
            }

            Assert.Equal("3,0", await OperatorJobAsync(npgsqlConnection, jobId_Running));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.AccountDisconnected}"));

            // The machine of the running job holds its heartbeat and lists the job.
            NodeHeldJob nodeHeldJob = new(jobId_Running, nodeJobClaimResult_A.ClaimId);
            Task<(HttpStatusCode StatusCode, NodeHeartbeatResult? NodeHeartbeatResult)> task_Held = await HoldHeartbeatAsync(nodeWebAPIHost, nodeId_A1, sessionToken_A1, [nodeHeldJob]);

            Stopwatch stopwatch = Stopwatch.StartNew();
            using (HttpResponseMessage httpResponseMessage_Disconnect = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/accounts/{nodeUser_A.UserId}/disconnect", key, "The fact disconnects an account."))
            {
                Assert.Equal((3, 3), await OperatorCountsAsync(httpResponseMessage_Disconnect));
            }

            (HttpStatusCode statusCode_Held, NodeHeartbeatResult? nodeHeartbeatResult_Held) = await task_Held.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"The held heartbeat was answered after {stopwatch.Elapsed}.");
            if (statusCode_Held == HttpStatusCode.OK)
            {
                NodeJobCancellation nodeJobCancellation = Assert.Single(nodeHeartbeatResult_Held!.NodeJobCancellations ?? []);
                Assert.Equal(jobId_Running, nodeJobCancellation.JobId);
                Assert.Equal(NodeJobReason.StoppedByOperator, nodeJobCancellation.Reason);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Unauthorized, statusCode_Held);
            }

            // The jobs of the account ended in one step, the one on the machine of the other account too.
            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Running));
            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Waiting));
            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_OnOther));
            using (HttpResponseMessage httpResponseMessage_Late = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Running}/complete", sessionToken_A1, new NodeJobCompleteRequest(nodeJobClaimResult_A.ClaimId, "{\"done\": 1}", null, null)))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Late.StatusCode);
            }

            // Its machines get 401 at their next request and at their next session.
            foreach (string sessionToken in new string[] { sessionToken_A1, sessionToken_A2 })
            {
                using HttpResponseMessage httpResponseMessage_Heartbeat = await PostJsonAsync(nodeWebAPIHost, "node/heartbeat?wait=0", sessionToken, NewHeartbeatRequest("0.1.0"));
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Heartbeat.StatusCode);
            }

            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE revoked_at IS NOT NULL AND id IN ('{nodeId_A1}', '{nodeId_A2}')"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node_session WHERE node_id IN ('{nodeId_A1}', '{nodeId_A2}')"));

            // The other account runs on: its machine, its running job and its waiting job on the machine it shared.
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE revoked_at IS NOT NULL AND id IN ('{nodeId_B1}', '{nodeId_Shared}')"));
            Assert.Equal("2,0", await OperatorJobAsync(npgsqlConnection, jobId_Other));
            Assert.Equal("1,0", await OperatorJobAsync(npgsqlConnection, jobId_OtherWaiting));
            NodeHeartbeatResult nodeHeartbeatResult_B = await HeartbeatAsync(nodeWebAPIHost, sessionToken_B1, "0.1.0", null, null, null, [new NodeHeldJob(jobId_Other, nodeJobClaimResult_B.ClaimId)]);
            Assert.Empty(nodeHeartbeatResult_B.NodeJobCancellations ?? []);
            using (HttpResponseMessage httpResponseMessage_Complete = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Other}/complete", sessionToken_B1, new NodeJobCompleteRequest(nodeJobClaimResult_B.ClaimId, "{\"done\": 2}", null, null)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Complete.StatusCode);
            }

            // The grants: all of A end, the ones of B stay, also on the machine they shared.
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node_access WHERE user_id = {nodeUser_A.UserId} AND revoked_at IS NULL"));
            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node_access WHERE user_id = {nodeUser_B.UserId} AND revoked_at IS NULL"));

            // Nothing is deleted.
            Assert.Equal("5", await ScalarAsync(npgsqlConnection, countJobs));
            Assert.Equal("4", await ScalarAsync(npgsqlConnection, countNodes));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, countPackages));

            // One event of severity Security for the account, with the numbers; the other account is not told.
            string events_A = $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser_A.UserId} AND type = {(int)NodeEventType.AccountDisconnected}";
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, events_A + $" AND severity = {(int)NodeEventSeverity.Security}"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, events_A));
            Assert.Equal("3 machines, 3 jobs", await ScalarAsync(npgsqlConnection, $"SELECT data ->> 'count' FROM node.event WHERE recipient_user_id = {nodeUser_A.UserId} AND type = {(int)NodeEventType.AccountDisconnected}"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser_B.UserId} AND type = {(int)NodeEventType.AccountDisconnected}"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.service_stop"));

            // A repeat answers 200 and ends nothing; the account is told again.
            using (HttpResponseMessage httpResponseMessage_Repeat = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/accounts/{nodeUser_A.UserId}/disconnect", key, "Disconnected again."))
            {
                Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage_Repeat));
            }

            Assert.Equal("2", await ScalarAsync(npgsqlConnection, events_A));
            Assert.Equal("0 machines, 0 jobs", await ScalarAsync(npgsqlConnection, $"SELECT data ->> 'count' FROM node.event WHERE recipient_user_id = {nodeUser_A.UserId} AND type = {(int)NodeEventType.AccountDisconnected} ORDER BY created_at DESC LIMIT 1"));
        }

        /// <summary>
        /// Proves D104 for what is already done: disconnecting an account leaves its succeeded job exactly as it was, with its result.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminAccountsController_Disconnect_KeepsTheResults()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.results");
            (Guid jobId, Guid claimId) = await StartedJobAsync(nodeWebAPIHost, npgsqlConnection, nodeUser, nodeId, sessionToken, packageId);
            using HttpResponseMessage httpResponseMessage_Complete = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken, new NodeJobCompleteRequest(claimId, "{\"done\": 1}", null, null));
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Complete.StatusCode);

            string select_Job = $"SELECT concat_ws('|', status, reason, result::text, finished_at) FROM node.job WHERE id = '{jobId}'";
            string? job_Before = await ScalarAsync(npgsqlConnection, select_Job);

            using HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/accounts/{nodeUser.UserId}/disconnect", key, "The fact keeps the results.");
            Assert.Equal((1, 0), await OperatorCountsAsync(httpResponseMessage));

            Assert.Equal(job_Before, await ScalarAsync(npgsqlConnection, select_Job));
            Assert.Contains("done", job_Before);
        }
    }
}
