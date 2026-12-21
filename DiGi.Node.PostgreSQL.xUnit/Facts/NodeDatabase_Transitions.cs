using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        // A ready machine holding one claimed job.
        private static async Task<(Guid NodeId, Guid JobId, Guid ClaimId)> ClaimTestNodeJobAsync(NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, NodeUser nodeUser, bool idempotent = true)
        {
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET idempotent = {(idempotent ? "TRUE" : "FALSE")} WHERE id = '{packageId}';");
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory);
            Assert.Equal(jobId, nodeClaimResult.NodeJob!.Id);

            return (nodeId, jobId, nodeClaimResult.NodeJob.ClaimId!.Value);
        }

        private static async Task<string?> JobAsync(NpgsqlConnection npgsqlConnection, Guid jobId, string columns)
        {
            return await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', {columns}) FROM {TableName.Job} WHERE id = '{jobId}'");
        }

        /// <summary>
        /// Verifies start, progress with its checkpoint and log, and the result, each once, with the history row of the claim.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_StartProgressComplete()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);

            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, Guid.NewGuid())).Outcome);
            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, claimId);
            Assert.Equal(NodeTransitionOutcome.Done, nodeTransitionResult.Outcome);
            Assert.Equal(NodeJobStatus.Running, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, claimId)).Outcome);

            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId, jobId, claimId, 2, 5, 10, "half", ["a", "b"], "{\"tile\": 2}", 2)).Outcome);
            nodeTransitionResult = await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId, jobId, claimId, 1, 1, 10, "old", ["c"], "{\"tile\": 1}", 1);
            Assert.Equal(NodeTransitionOutcome.Done, nodeTransitionResult.Outcome);
            Assert.False(nodeTransitionResult.Cancel);
            Assert.Equal(5, nodeTransitionResult.NodeJob!.ProgressCurrent);
            Assert.Equal("half", nodeTransitionResult.NodeJob.ProgressMessage);
            Assert.Equal(2, nodeTransitionResult.NodeJob.CheckpointSeq);
            Assert.Contains("2", nodeTransitionResult.NodeJob.CheckpointJson);
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.JobLog, $"job_id = '{jobId}'"));

            NodeJobMeasures nodeJobMeasures = new(1000, 12.5, 4, 100, 200, null, 2000, 50);
            Assert.Equal(NodeTransitionOutcome.Invalid, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{", null, null)).Outcome);
            nodeTransitionResult = await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{\"done\": 10}", "{}", nodeJobMeasures);
            Assert.Equal(NodeTransitionOutcome.Done, nodeTransitionResult.Outcome);
            Assert.Equal(NodeJobStatus.Succeeded, nodeTransitionResult.NodeJob!.Status);
            Assert.False(nodeTransitionResult.NodeJob.FinishedLate);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{\"done\": 10}", null, null)).Outcome);

            Assert.Equal("10,1000,16,50", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', end_status, peak_memory_mib, granted_threads, units) FROM {TableName.JobClaim} WHERE id = '{claimId}'"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobStarted));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobSucceeded));
        }

        /// <summary>
        /// Verifies that a failed job stores its error once and takes no result afterwards.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_Fail()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);

            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.FailNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Crash, "Error", new string('x', 5000), null, null);
            Assert.Equal(NodeTransitionOutcome.Done, nodeTransitionResult.Outcome);
            Assert.Equal(NodeJobStatus.Failed, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(4000, nodeTransitionResult.NodeJob.ErrorMessage!.Length);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.FailNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Crash, "Error", "x", null, null)).Outcome);
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null)).Outcome);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobFailed));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobResultUnused));
        }

        /// <summary>
        /// Verifies a cancel of a running job, seen by its machine and confirmed, with one unused-result event for a late result.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_Cancel()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);

            Assert.Equal(NodeTransitionOutcome.NotFound, (await npgsqlConnection.CancelNodeJobAsync(jobId, nodeUser_Other.UserId, null)).Outcome);
            Assert.Equal(NodeTransitionOutcome.NotFound, (await npgsqlConnection.CancelNodeJobAsync(jobId, nodeUser_Other.UserId, nodeId)).Outcome);
            Assert.Equal(NodeJobStatus.CancelRequested, (await npgsqlConnection.CancelNodeJobAsync(jobId, nodeUser.UserId, null)).NodeJob!.Status);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.CancelNodeJobAsync(jobId, nodeUser.UserId, null)).Outcome);

            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId, jobId, claimId, 1, null, null, null, null, null, 0);
            Assert.True(nodeTransitionResult.Cancel);
            Assert.Equal(NodeJobReason.User, nodeTransitionResult.NodeJobReason);

            nodeTransitionResult = await npgsqlConnection.AcknowledgeNodeJobCancellationAsync(nodeId, jobId, claimId, NodeJobReason.Undefined, null);
            Assert.Equal(NodeJobStatus.Canceled, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(NodeJobReason.User, nodeTransitionResult.NodeJob.Reason);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.AcknowledgeNodeJobCancellationAsync(nodeId, jobId, claimId, NodeJobReason.Undefined, null)).Outcome);

            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null)).Outcome);
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null)).Outcome);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobCanceled));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobResultUnused));

            Guid jobId_Queued = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection), nodeId);
            Assert.Equal(NodeJobStatus.Canceled, (await npgsqlConnection.CancelNodeJobAsync(jobId_Queued, nodeUser.UserId, null)).NodeJob!.Status);
        }

        /// <summary>
        /// Verifies that a hand-back returns a job that may run again to the queue without counting the attempt, from the web and from the machine, and is refused otherwise.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_HandBack()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);

            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.HandBackNodeJobAsync(nodeId, jobId, nodeUser.UserId)).Outcome);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.HandBackNodeJobAsync(nodeId, jobId, nodeUser.UserId)).Outcome);
            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.AcknowledgeNodeJobCancellationAsync(nodeId, jobId, claimId, NodeJobReason.Undefined, null);
            Assert.Equal(NodeJobStatus.Queued, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal("0,16,t", await JobAsync(npgsqlConnection, jobId, $"attempts, reason, handed_back_node_id = '{nodeId}'"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobHandedBack));

            (Guid nodeId_Tray, Guid jobId_Tray, Guid claimId_Tray) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            Assert.Equal(NodeJobStatus.Queued, (await npgsqlConnection.AbandonNodeJobAsync(nodeId_Tray, jobId_Tray, claimId_Tray, NodeJobReason.HandedBack, false, null)).NodeJob!.Status);
            Assert.Equal("0", await JobAsync(npgsqlConnection, jobId_Tray, "attempts"));

            (Guid nodeId_Once, Guid jobId_Once, Guid claimId_Once) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, false);
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.HandBackNodeJobAsync(nodeId_Once, jobId_Once, nodeUser.UserId)).Outcome);
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.AbandonNodeJobAsync(nodeId_Once, jobId_Once, claimId_Once, NodeJobReason.HandedBack, true, null)).Outcome);
        }

        /// <summary>
        /// Verifies that an abandoned job is interrupted at once and that one that may not run again expires when its worker is gone.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_Abandon()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, false);

            Assert.Equal(NodeTransitionOutcome.Invalid, (await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Undefined, true, null)).Outcome);
            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Sleep, true, null);
            Assert.Equal(NodeJobStatus.Interrupted, nodeTransitionResult.NodeJob!.Status);
            Assert.NotNull(nodeTransitionResult.NodeJob.InterruptedAt);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Sleep, true, null)).Outcome);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobInterrupted));

            nodeTransitionResult = await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.NodeExit, false, null);
            Assert.Equal(NodeJobStatus.Expired, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobExpired));
        }

        /// <summary>
        /// Verifies that a resume with a live worker keeps the claim and the attempts, also from the queue, and that a resume after a restart makes a new claim once.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_Resume()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, claimId);
            await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId, jobId, claimId, 1, 1, 2, null, null, "{\"tile\": 1}", 1);
            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Sleep, true, null);

            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, true, "live");
            Assert.Equal(NodeTransitionOutcome.Done, nodeTransitionResult.Outcome);
            Assert.Equal(NodeJobStatus.Running, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(claimId, nodeTransitionResult.NodeJob.ClaimId);
            Assert.Equal(1, nodeTransitionResult.NodeJob.Attempts);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobResumed));

            // As the sweep leaves it after the window.
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 1, interrupted_at = now() - interval '1 hour', job_token_hash = NULL;");
            Assert.Equal(NodeJobStatus.Running, (await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, true, "queued")).NodeJob!.Status);

            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Shutdown, false, null);
            nodeTransitionResult = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, false, "restart");
            Assert.Equal(NodeTransitionOutcome.Done, nodeTransitionResult.Outcome);
            Assert.Equal(NodeJobStatus.Claimed, nodeTransitionResult.NodeJob!.Status);
            Assert.NotEqual(claimId, nodeTransitionResult.NodeJob.ClaimId);
            Assert.Equal(2, nodeTransitionResult.NodeJob.Attempts);
            Assert.Contains("1", nodeTransitionResult.NodeJob.CheckpointJson);

            NodeTransitionResult nodeTransitionResult_Repeated = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, false, "restart_2");
            Assert.Equal(NodeTransitionOutcome.Repeated, nodeTransitionResult_Repeated.Outcome);
            Assert.Equal(nodeTransitionResult.NodeJob.ClaimId, nodeTransitionResult_Repeated.NodeJob!.ClaimId);
            Assert.Equal("2,restart_2", await JobAsync(npgsqlConnection, jobId, "attempts, job_token_hash"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.JobClaim, $"resumed_from_claim_id = '{claimId}'"));
        }

        /// <summary>
        /// Verifies the refusals of a resume: a stopped service, another machine, a revoked access, a job handed back, the limit of 24 hours and a job that may not run again.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_Resume_Refusals()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, false);
            Guid nodeId_Other = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Sleep, true, null);

            async Task<NodeTransitionOutcome> OutcomeAsync(Guid id)
            {
                return (await npgsqlConnection.ResumeNodeJobAsync(id, jobId, claimId, true, Guid.NewGuid().ToString("N"))).Outcome;
            }

            Assert.Equal(NodeTransitionOutcome.Conflict, await OutcomeAsync(nodeId_Other));

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.ServiceStop} (id, stop_reason) VALUES (gen_random_uuid(), 'fact');");
            Assert.Equal(NodeTransitionOutcome.Unavailable, await OutcomeAsync(nodeId));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ServiceStop} SET resumed_at = now();");

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NodeAccess} SET revoked_at = now() WHERE node_id = '{nodeId}';");
            Assert.Equal(NodeTransitionOutcome.Conflict, await OutcomeAsync(nodeId));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NodeAccess} SET revoked_at = NULL;");

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET interrupted_at = now() - interval '25 hours';");
            Assert.Equal(NodeTransitionOutcome.Conflict, await OutcomeAsync(nodeId));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 1, interrupted_at = NULL;");
            Assert.Equal(NodeTransitionOutcome.Conflict, await OutcomeAsync(nodeId));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 5, interrupted_at = now();");
            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, false, "restart");
            Assert.Equal(NodeJobStatus.Expired, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(NodeTransitionOutcome.NotFound, (await npgsqlConnection.ResumeNodeJobAsync(Guid.NewGuid(), jobId, claimId, true, "unknown")).Outcome);
        }

        /// <summary>
        /// Verifies that a claim by another machine and a resume at the same moment leave exactly one holder.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_ClaimAndResume_ExactlyOneWins()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId_Other = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            ConnectionData connectionData = RequiredNodeConnectionData();

            for (int i = 0; i < 5; i++)
            {
                await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Job}; DELETE FROM {TableName.Node} WHERE id <> '{nodeId_Other}';");
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET budget_threads = 0 WHERE id = '{nodeId_Other}';");
                (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET budget_threads = 16; UPDATE {TableName.Job} SET status = 1, interrupted_at = now() - interval '11 minutes', job_token_hash = NULL;");

                Task<NodeClaimResult> task_Claim = Task.Run(async () =>
                {
                    await using NpgsqlConnection npgsqlConnection_Task = await OpenAsync(connectionData);
                    return await ClaimAsync(npgsqlConnection_Task, nodeId_Other, testUserDirectory);
                });
                Task<NodeTransitionResult> task_Resume = Task.Run(async () =>
                {
                    await using NpgsqlConnection npgsqlConnection_Task = await OpenAsync(connectionData);
                    return await npgsqlConnection_Task.ResumeNodeJobAsync(nodeId, jobId, claimId, true, Guid.NewGuid().ToString("N"));
                });
                await Task.WhenAll(task_Claim, task_Resume);

                bool claimed = (await task_Claim).Outcome == NodeClaimOutcome.Claimed;
                bool resumed = (await task_Resume).Outcome == NodeTransitionOutcome.Done;
                Assert.NotEqual(claimed, resumed);
                Assert.Equal((claimed ? nodeId_Other : nodeId).ToString(), await JobAsync(npgsqlConnection, jobId, "claimed_node_id"));
            }
        }

        /// <summary>
        /// Verifies which late results are kept: from an interrupted job, from one expired within seven days and from the earlier claim of a job that another machine now runs.
        /// </summary>
        [MediumSkippableFact]
        public async Task Transition_Complete_Late()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();

            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Sleep, true, null);
            Assert.Equal(NodeJobStatus.Succeeded, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null)).NodeJob!.Status);

            (nodeId, jobId, claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, false);
            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.NodeExit, false, null);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET finished_at = now() - interval '8 days' WHERE id = '{jobId}';");
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null)).Outcome);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET finished_at = now() - interval '6 days' WHERE id = '{jobId}';");
            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null);
            Assert.Equal(NodeJobStatus.Succeeded, nodeTransitionResult.NodeJob!.Status);
            Assert.True(nodeTransitionResult.NodeJob.FinishedLate);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobFinishedLate));

            (nodeId, jobId, claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            Guid nodeId_Other = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 1, interrupted_at = now() - interval '11 minutes', job_token_hash = NULL WHERE id = '{jobId}';");
            NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId_Other, testUserDirectory);
            Assert.Equal(jobId, nodeClaimResult.NodeJob!.Id);

            Assert.Equal(NodeJobStatus.Succeeded, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null)).NodeJob!.Status);
            nodeTransitionResult = await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId_Other, jobId, nodeClaimResult.NodeJob.ClaimId!.Value, 1, null, null, null, null, null, 0);
            Assert.True(nodeTransitionResult.Cancel);
            Assert.Equal(NodeJobReason.CompletedElsewhere, nodeTransitionResult.NodeJobReason);
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.CompleteNodeJobAsync(nodeId_Other, jobId, nodeClaimResult.NodeJob.ClaimId.Value, "{}", null, null)).Outcome);
        }
    }
}
