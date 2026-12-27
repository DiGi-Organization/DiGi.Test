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
        /// Proves "Stop now, everything" at its routes (04 §5.1, D93): a held heartbeat is answered within 5 seconds of the stop (here well under 3) and carries the cancel of the held job with the reason <c>StoppedByOperator</c> and the code of a stopped service, the progress of the job tells the tray to cancel with that reason, running and claimed jobs are <c>Canceled</c> in one step, a late result of either is refused with 409, the waiting job stays queued, nothing is handed out, a repeat of the stop answers 200 and ends nothing, and the stop is stored: a second host over the same database - a restart - answers every machine with the stopped service and every user route with 503 until <c>resume</c> lifts it. After <c>resume</c> the waiting job is claimed again, and a second <c>resume</c> answers 200.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminStopController_StopEverything_SurvivesRestart()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa_1 = NewNodeKey();
            using ECDsa eCDsa_2 = NewNodeKey();
            Guid nodeId_1 = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa_1);
            Guid nodeId_2 = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Studio", eCDsa_2);
            string sessionToken_1 = await SessionTokenAsync(nodeWebAPIHost, nodeId_1, eCDsa_1);
            string sessionToken_2 = await SessionTokenAsync(nodeWebAPIHost, nodeId_2, eCDsa_2);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_1, 26100);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_2, 26100);

            Guid packageId_1 = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.one");
            Guid packageId_2 = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.two");
            Guid jobId_Running = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId_1, nodeId_1);
            Guid jobId_Claimed = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId_2, nodeId_2);
            NodeJobClaimResult nodeJobClaimResult_Running = await ClaimAsync(nodeWebAPIHost, sessionToken_1);
            NodeJobClaimResult nodeJobClaimResult_Claimed = await ClaimAsync(nodeWebAPIHost, sessionToken_2);
            Assert.Equal(jobId_Running, nodeJobClaimResult_Running.JobId);
            Assert.Equal(jobId_Claimed, nodeJobClaimResult_Claimed.JobId);
            using (HttpResponseMessage httpResponseMessage_Start = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Running}/start", sessionToken_1, new NodeJobRequest(nodeJobClaimResult_Running.ClaimId)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Start.StatusCode);
            }

            Guid jobId_Waiting = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId_1, nodeId_1);
            Assert.Equal("3,0", await OperatorJobAsync(npgsqlConnection, jobId_Running));
            Assert.Equal("2,0", await OperatorJobAsync(npgsqlConnection, jobId_Claimed));

            // The machine of the running job holds its heartbeat, as the tray does, and lists the job.
            NodeHeldJob nodeHeldJob = new(jobId_Running, nodeJobClaimResult_Running.ClaimId);
            Task<(HttpStatusCode StatusCode, NodeHeartbeatResult? NodeHeartbeatResult)> task_Held = await HoldHeartbeatAsync(nodeWebAPIHost, nodeId_1, sessionToken_1, [nodeHeldJob]);

            Stopwatch stopwatch = Stopwatch.StartNew();
            string reason = "The fact stops everything.";
            using (HttpResponseMessage httpResponseMessage_Stop = await SendOperatorReasonAsync(nodeWebAPIHost, "node/admin/stop", key, reason))
            {
                Assert.Equal((0, 2), await OperatorCountsAsync(httpResponseMessage_Stop));
            }

            // The held heartbeat is answered at once, not when its hold ends, and it carries the cancel.
            (HttpStatusCode statusCode_Held, NodeHeartbeatResult? nodeHeartbeatResult_Held) = await task_Held.WaitAsync(TimeSpan.FromSeconds(5));
            stopwatch.Stop();
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"The held heartbeat was answered after {stopwatch.Elapsed}.");
            Assert.Equal(HttpStatusCode.OK, statusCode_Held);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NodeServiceDisabled, nodeHeartbeatResult_Held!.Code);
            NodeJobCancellation nodeJobCancellation = Assert.Single(nodeHeartbeatResult_Held.NodeJobCancellations ?? []);
            Assert.Equal(jobId_Running, nodeJobCancellation.JobId);
            Assert.Equal(NodeJobReason.StoppedByOperator, nodeJobCancellation.Reason);

            // Both jobs ended in one step, as Canceled with the reason of the operator, and the waiting one waits.
            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Running));
            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Claimed));
            Assert.Equal("1,0", await OperatorJobAsync(npgsqlConnection, jobId_Waiting));
            Assert.Equal(reason, await ScalarAsync(npgsqlConnection, "SELECT stop_reason FROM node.service_stop WHERE resumed_at IS NULL"));

            // The tray sees the cancel with its reason on the next progress, and then ends the worker without a grace period.
            NodeJobProgressRequest nodeJobProgressRequest = new(nodeJobClaimResult_Running.ClaimId, 2, 1, 2, "half", ["line one"], null, 0, 25, 2048);
            using (HttpResponseMessage httpResponseMessage_Progress = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Running}/progress", sessionToken_1, nodeJobProgressRequest))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Progress.StatusCode);
                NodeJobProgressResult? nodeJobProgressResult = Core.Convert.ToDiGi<NodeJobProgressResult>(await httpResponseMessage_Progress.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.True(nodeJobProgressResult!.Cancel);
                Assert.Equal(NodeJobReason.StoppedByOperator, nodeJobProgressResult.Reason);
            }

            // A result that arrives later is refused, for the running and for the claimed job.
            using (HttpResponseMessage httpResponseMessage_Complete = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Running}/complete", sessionToken_1, new NodeJobCompleteRequest(nodeJobClaimResult_Running.ClaimId, "{\"done\": 1}", null, null)))
            {
                Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage_Complete.StatusCode);
            }

            using (HttpResponseMessage httpResponseMessage_Complete = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Claimed}/complete", sessionToken_2, new NodeJobCompleteRequest(nodeJobClaimResult_Claimed.ClaimId, "{\"done\": 1}", null, null)))
            {
                Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage_Complete.StatusCode);
            }

            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Running));
            Assert.True(string.IsNullOrEmpty(await ScalarAsync(npgsqlConnection, $"SELECT result FROM node.job WHERE id = '{jobId_Running}'")), "The refused result was stored.");

            // Nothing is handed out while the stop lasts, and a second stop is a repeat.
            using (HttpResponseMessage httpResponseMessage_Claim = await PostJsonAsync(nodeWebAPIHost, "node/jobs/claim", sessionToken_1, null))
            {
                Assert.Equal(HttpStatusCode.NoContent, httpResponseMessage_Claim.StatusCode);
            }

            using (HttpResponseMessage httpResponseMessage_Repeat = await SendOperatorReasonAsync(nodeWebAPIHost, "node/admin/stop", key, "Stopped again."))
            {
                Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage_Repeat));
            }

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.service_stop"));

            // A restart: a new host over the same database knows the stop without being told.
            await using (NodeWebAPIHost nodeWebAPIHost_Restarted = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key)))
            {
                // The accounts live in the user database, which a restart does not touch.
                nodeWebAPIHost_Restarted.UserDirectory.Add(nodeUser);
                NodeHeartbeatResult nodeHeartbeatResult_Restarted = await HeartbeatAsync(nodeWebAPIHost_Restarted, sessionToken_1, "0.1.0");
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NodeServiceDisabled, nodeHeartbeatResult_Restarted.Code);

                using (HttpResponseMessage httpResponseMessage_User = await SendUserAsync(nodeWebAPIHost_Restarted, HttpMethod.Get, "node/user/nodes", SessionOf(nodeWebAPIHost_Restarted, nodeUser)))
                {
                    Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NodeServiceDisabled, await NodeErrorCodeAsync(httpResponseMessage_User, HttpStatusCode.ServiceUnavailable));
                }

                using (HttpResponseMessage httpResponseMessage_Claim = await PostJsonAsync(nodeWebAPIHost_Restarted, "node/jobs/claim", sessionToken_1, null))
                {
                    Assert.Equal(HttpStatusCode.NoContent, httpResponseMessage_Claim.StatusCode);
                }

                // The operator routes work while the service is stopped: it is the operator who lifts the stop, and only the route does.
                using (HttpResponseMessage httpResponseMessage_Resume = await SendOperatorReasonAsync(nodeWebAPIHost_Restarted, "node/admin/resume", key, "The fact lifts the stop."))
                {
                    Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage_Resume));
                }

                Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.service_stop WHERE resumed_at IS NULL"));
                Assert.Equal("The fact lifts the stop.", await ScalarAsync(npgsqlConnection, "SELECT resume_reason FROM node.service_stop"));

                // The waiting job is claimed again, by the machine it names (the heartbeat above carried no budget, so the machine reports it again).
                await MakeMachineClaimableAsync(nodeWebAPIHost_Restarted, sessionToken_1, 26100);
                NodeJobClaimResult nodeJobClaimResult_Resumed = await ClaimAsync(nodeWebAPIHost_Restarted, sessionToken_1);
                Assert.Equal(jobId_Waiting, nodeJobClaimResult_Resumed.JobId);

                using (HttpResponseMessage httpResponseMessage_User = await SendUserAsync(nodeWebAPIHost_Restarted, HttpMethod.Get, "node/user/nodes", SessionOf(nodeWebAPIHost_Restarted, nodeUser)))
                {
                    Assert.Equal(HttpStatusCode.OK, httpResponseMessage_User.StatusCode);
                }

                using (HttpResponseMessage httpResponseMessage_Repeat = await SendOperatorReasonAsync(nodeWebAPIHost_Restarted, "node/admin/resume", key, "Resumed again."))
                {
                    Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage_Repeat));
                }
            }
        }

        /// <summary>
        /// Proves "Stop now, one package" at its route (04 §5.1, D93): the package is withdrawn and its running, claimed and waiting jobs are <c>Canceled</c> with the reason <c>StoppedByOperator</c> in one step, a late result of one of them is refused with 409, the job of another package runs on and completes, the service is not stopped (another package can still be claimed), an unknown package answers 404, and a repeat answers 200 and ends nothing.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminStopController_StopPackage_WithdrawsOnlyThatPackage()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa_1 = NewNodeKey();
            using ECDsa eCDsa_2 = NewNodeKey();
            Guid nodeId_1 = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa_1);
            Guid nodeId_2 = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Studio", eCDsa_2);
            string sessionToken_1 = await SessionTokenAsync(nodeWebAPIHost, nodeId_1, eCDsa_1);
            string sessionToken_2 = await SessionTokenAsync(nodeWebAPIHost, nodeId_2, eCDsa_2);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_1, 26100);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_2, 26100);

            Guid packageId_Stopped = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.stopped");
            Guid packageId_Other = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.other");
            Guid jobId_Held = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId_Stopped, nodeId_1);
            Guid jobId_Other = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId_Other, nodeId_2);
            NodeJobClaimResult nodeJobClaimResult_Held = await ClaimAsync(nodeWebAPIHost, sessionToken_1);
            NodeJobClaimResult nodeJobClaimResult_Other = await ClaimAsync(nodeWebAPIHost, sessionToken_2);
            Assert.Equal(jobId_Held, nodeJobClaimResult_Held.JobId);
            Assert.Equal(jobId_Other, nodeJobClaimResult_Other.JobId);
            Guid jobId_Waiting = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId_Stopped, nodeId_1);

            NodeHeldJob nodeHeldJob = new(jobId_Held, nodeJobClaimResult_Held.ClaimId);
            Task<(HttpStatusCode StatusCode, NodeHeartbeatResult? NodeHeartbeatResult)> task_Held = await HoldHeartbeatAsync(nodeWebAPIHost, nodeId_1, sessionToken_1, [nodeHeldJob]);

            using (HttpResponseMessage httpResponseMessage_Unknown = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/packages/{Guid.NewGuid()}/stop", key, "No such package."))
            {
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotFound, await NodeErrorCodeAsync(httpResponseMessage_Unknown, HttpStatusCode.NotFound));
            }

            Assert.False(task_Held.IsCompleted);

            Stopwatch stopwatch = Stopwatch.StartNew();
            using (HttpResponseMessage httpResponseMessage_Stop = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/packages/{packageId_Stopped}/stop", key, "The fact stops one package."))
            {
                Assert.Equal((0, 2), await OperatorCountsAsync(httpResponseMessage_Stop));
            }

            NodeHeartbeatResult nodeHeartbeatResult_Held = (await task_Held.WaitAsync(TimeSpan.FromSeconds(5))).NodeHeartbeatResult!;
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"The held heartbeat was answered after {stopwatch.Elapsed}.");
            NodeJobCancellation nodeJobCancellation = Assert.Single(nodeHeartbeatResult_Held.NodeJobCancellations ?? []);
            Assert.Equal(jobId_Held, nodeJobCancellation.JobId);
            Assert.Equal(NodeJobReason.StoppedByOperator, nodeJobCancellation.Reason);

            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Held));
            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Waiting));
            Assert.Equal("2,0", await OperatorJobAsync(npgsqlConnection, jobId_Other));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.package WHERE disabled_at IS NOT NULL AND id = '{packageId_Stopped}'"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.package WHERE disabled_at IS NOT NULL AND id = '{packageId_Other}'"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.service_stop"));

            using (HttpResponseMessage httpResponseMessage_Late = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Held}/complete", sessionToken_1, new NodeJobCompleteRequest(nodeJobClaimResult_Held.ClaimId, "{\"done\": 1}", null, null)))
            {
                Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage_Late.StatusCode);
            }

            // The job of the other package runs on and completes; the service still hands out its jobs.
            using (HttpResponseMessage httpResponseMessage_Other = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Other}/complete", sessionToken_2, new NodeJobCompleteRequest(nodeJobClaimResult_Other.ClaimId, "{\"done\": 2}", null, null)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Other.StatusCode);
            }

            Assert.Equal("10,0", await OperatorJobAsync(npgsqlConnection, jobId_Other));
            Guid jobId_Next = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId_Other, nodeId_2);
            Assert.Equal(jobId_Next, (await ClaimAsync(nodeWebAPIHost, sessionToken_2)).JobId);

            // A repeat is a repeat: 200, nothing more ended.
            using (HttpResponseMessage httpResponseMessage_Repeat = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/packages/{packageId_Stopped}/stop", key, "Stopped again."))
            {
                Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage_Repeat));
            }
        }

        /// <summary>
        /// Proves the reason of the operator routes that stop and resume (04 §5.1: every action is logged with its reason): a missing, blank, whitespace, numeric or longer than 500 characters reason, a reason with a control character, a body that is not JSON and a body that is not an object are refused with 400 and change nothing, while a reason of exactly 500 characters is accepted.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminStopController_ReasonIsRequired()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.reason");

            string[] bodies =
            [
                "{}",
                "{\"Reason\":null}",
                "{\"Reason\":\"\"}",
                "{\"Reason\":\"   \"}",
                "{\"Reason\":5}",
                "{\"Reason\":\"" + new string('a', 501) + "\"}",
                "{\"Reason\":\"" + new string(' ', 10) + new string('a', 495) + new string(' ', 10) + "x\\u0000\"}",
                "{\"Reason\":\"two\\nlines\"}",
                "{\"Reason\":{\"a\":1}}",
                "[\"Reason\"]",
                "\"Reason\"",
            ];

            foreach (string route in new string[] { "node/admin/stop", "node/admin/resume", $"node/admin/packages/{packageId}/stop", "node/admin/accounts/1/disconnect" })
            {
                foreach (string body in bodies)
                {
                    using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, route, key, body);
                    Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.BadRequest, $"{route} with {body}: {(int)httpResponseMessage.StatusCode}");
                }

                // Not JSON at all.
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, route) { Content = new StringContent("Reason=fact", System.Text.Encoding.UTF8, "text/plain") };
                httpRequestMessage.Headers.Add("key", key);
                using HttpResponseMessage httpResponseMessage_Text = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.True(httpResponseMessage_Text.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType, $"{route} with a text body: {(int)httpResponseMessage_Text.StatusCode}");
            }

            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.service_stop"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.package WHERE disabled_at IS NOT NULL"));

            // The longest reason is 500 characters; a resume with nothing stopped is a repeat and changes nothing.
            using HttpResponseMessage httpResponseMessage_Longest = await SendOperatorReasonAsync(nodeWebAPIHost, "node/admin/resume", key, new string('a', 500));
            Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage_Longest));
        }

        /// <summary>
        /// Proves that "Stop now, everything" also ends the jobs that are not at work at that moment (04 §5.1): one whose cancellation waits for the machine and one that is interrupted are both <c>Canceled</c> with the reason of the operator.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminStopController_StopEverything_CancelRequestedAndInterrupted()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.states");

            (Guid jobId_Interrupted, Guid claimId_Interrupted) = await StartedJobAsync(nodeWebAPIHost, npgsqlConnection, nodeUser, nodeId, sessionToken, packageId);
            using HttpResponseMessage httpResponseMessage_Abandon = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Interrupted}/abandon", sessionToken, new NodeJobAbandonRequest(claimId_Interrupted, NodeJobReason.Shutdown, true, null));
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Abandon.StatusCode);
            // The interrupted job keeps its part of the budget (DiGi.Node#43), so it is made small enough for a second job beside it.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET reserved_threads = 1 WHERE id = '{jobId_Interrupted}'");
            (Guid jobId_Requested, _) = await StartedJobAsync(nodeWebAPIHost, npgsqlConnection, nodeUser, nodeId, sessionToken, packageId);
            using HttpResponseMessage httpResponseMessage_Cancel = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId_Requested}/cancel", SessionOf(nodeWebAPIHost, nodeUser));
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Cancel.StatusCode);
            Assert.StartsWith("4,", await OperatorJobAsync(npgsqlConnection, jobId_Requested));
            Assert.StartsWith("5,", await OperatorJobAsync(npgsqlConnection, jobId_Interrupted));

            using HttpResponseMessage httpResponseMessage_Stop = await SendOperatorReasonAsync(nodeWebAPIHost, "node/admin/stop", key, "The fact stops the waiting states.");
            Assert.Equal((0, 2), await OperatorCountsAsync(httpResponseMessage_Stop));

            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Requested));
            Assert.Equal("12,27", await OperatorJobAsync(npgsqlConnection, jobId_Interrupted));
        }
    }
}
