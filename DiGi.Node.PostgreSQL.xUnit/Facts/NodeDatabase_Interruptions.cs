using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    // The facts of 16 §10, one behaviour each. The claim against a resume is Transition_ClaimAndResume_ExactlyOneWins.
    public partial class Facts
    {
        private const string checkpoint = "{\"tile\": 7}";

        // A running job of a ready machine, with one saved checkpoint.
        private static async Task<(NpgsqlConnection Connection, TestUserDirectory Directory, NodeUser NodeUser, Guid NodeId, Guid JobId, Guid ClaimId)> RunningNodeJobAsync(bool idempotent = true)
        {
            NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, idempotent);
            await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, claimId);
            await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId, jobId, claimId, 1, 1, 2, null, null, checkpoint, 2);

            return (npgsqlConnection, testUserDirectory, nodeUser, nodeId, jobId, claimId);
        }

        // As it is when the machine has been silent for the given time.
        private static async Task SilentAsync(NpgsqlConnection npgsqlConnection, string age)
        {
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET claimed_at = claimed_at - interval '{age}', interrupted_at = interrupted_at - interval '{age}', finished_at = finished_at - interval '{age}';");
            await npgsqlConnection.SweepNodeJobsAsync(null, null);
        }

        // The window has ended and another machine of the account has taken the job.
        private static async Task<(Guid NodeId, Guid ClaimId)> MoveNodeJobAsync(NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, NodeUser nodeUser, Guid jobId)
        {
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await SilentAsync(npgsqlConnection, "3 minutes");
            await SilentAsync(npgsqlConnection, "11 minutes");
            NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory);
            Assert.Equal(jobId, nodeClaimResult.NodeJob!.Id);

            return (nodeId, nodeClaimResult.NodeJob.ClaimId!.Value);
        }

        private static async Task<NodeTransitionResult> CompleteAsync(NpgsqlConnection npgsqlConnection, Guid nodeId, Guid jobId, Guid claimId)
        {
            return await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null);
        }

        /// <summary>
        /// Verifies that the sweep interrupts the job of a silent machine.
        /// </summary>
        [MediumSkippableFact]
        public async Task Sweep_SilentMachine_Interrupted()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, _, Guid jobId, _) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;

            await SilentAsync(npgsqlConnection, "3 minutes");

            Assert.Equal("5,5", await JobAsync(npgsqlConnection, jobId, "status, reason"));
        }

        /// <summary>
        /// Verifies that a resume with a live worker keeps the claim and the attempts.
        /// </summary>
        [MediumSkippableFact]
        public async Task Resume_LiveWorker_KeepsAttempts()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await SilentAsync(npgsqlConnection, "3 minutes");

            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, true, "live");

            Assert.Equal(NodeJobStatus.Running, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(claimId, nodeTransitionResult.NodeJob.ClaimId);
            Assert.Equal(1, nodeTransitionResult.NodeJob.Attempts);
        }

        /// <summary>
        /// Verifies that a resume after a restart makes a new claim, adds an attempt and returns the checkpoint.
        /// </summary>
        [MediumSkippableFact]
        public async Task Resume_AfterRestart_AddsAttemptAndReturnsCheckpoint()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;

            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, false, "restart");

            Assert.NotEqual(claimId, nodeTransitionResult.NodeJob!.ClaimId);
            Assert.Equal(2, nodeTransitionResult.NodeJob.Attempts);
            Assert.Contains("7", nodeTransitionResult.NodeJob.CheckpointJson);
        }

        /// <summary>
        /// Verifies that a repeated resume after a restart returns the same claim and adds no attempt.
        /// </summary>
        [MediumSkippableFact]
        public async Task Resume_AfterRestartRepeated_SameClaim()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, false, "restart");

            NodeTransitionResult nodeTransitionResult_Repeated = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, false, "restart_2");

            Assert.Equal(NodeTransitionOutcome.Repeated, nodeTransitionResult_Repeated.Outcome);
            Assert.Equal(nodeTransitionResult.NodeJob!.ClaimId, nodeTransitionResult_Repeated.NodeJob!.ClaimId);
            Assert.Equal("2,restart_2", await JobAsync(npgsqlConnection, jobId, "attempts, job_token_hash"));
        }

        /// <summary>
        /// Verifies that another machine cannot resume the job.
        /// </summary>
        [MediumSkippableFact]
        public async Task Resume_OtherMachine_Conflict()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, NodeUser nodeUser, _, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            Guid nodeId_Other = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);

            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.ResumeNodeJobAsync(nodeId_Other, jobId, claimId, true, "other")).Outcome);
        }

        /// <summary>
        /// Verifies that the window returns a job that may run again to the queue.
        /// </summary>
        [MediumSkippableFact]
        public async Task Window_ReRunnable_Queued()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, _, Guid jobId, _) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;

            await SilentAsync(npgsqlConnection, "3 minutes");
            await SilentAsync(npgsqlConnection, "11 minutes");

            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId, "status"));
        }

        /// <summary>
        /// Verifies that a job that may not run again stays interrupted after the window.
        /// </summary>
        [MediumSkippableFact]
        public async Task Window_NotReRunnable_StaysInterrupted()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, _, Guid jobId, _) = await RunningNodeJobAsync(false);
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;

            await SilentAsync(npgsqlConnection, "3 minutes");
            await SilentAsync(npgsqlConnection, "11 minutes");

            Assert.Equal("5", await JobAsync(npgsqlConnection, jobId, "status"));
        }

        /// <summary>
        /// Verifies that the machine takes its job back from the queue.
        /// </summary>
        [MediumSkippableFact]
        public async Task Resume_FromQueue_TakesJobBack()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await SilentAsync(npgsqlConnection, "3 minutes");
            await SilentAsync(npgsqlConnection, "11 minutes");

            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, true, "queued");

            Assert.Equal(NodeJobStatus.Running, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(claimId, nodeTransitionResult.NodeJob.ClaimId);
        }

        /// <summary>
        /// Verifies that a resume is refused once another machine holds the job.
        /// </summary>
        [MediumSkippableFact]
        public async Task Resume_AfterAnotherClaim_Conflict()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, NodeUser nodeUser, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await MoveNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, jobId);

            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, true, "late")).Outcome);
        }

        /// <summary>
        /// Verifies that a job that may not run again expires after 24 hours.
        /// </summary>
        [MediumSkippableFact]
        public async Task Limit_NotReRunnable_ExpiresAfter24Hours()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, _, Guid jobId, _) = await RunningNodeJobAsync(false);
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;

            await SilentAsync(npgsqlConnection, "3 minutes");
            await SilentAsync(npgsqlConnection, "25 hours");

            Assert.Equal("13", await JobAsync(npgsqlConnection, jobId, "status"));
        }

        /// <summary>
        /// Verifies that a job that may not run again expires at once when its worker is gone.
        /// </summary>
        [MediumSkippableFact]
        public async Task Abandon_WorkerGone_NotReRunnable_ExpiresAtOnce()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync(false);
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;

            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.NodeExit, false, null);

            Assert.Equal("13", await JobAsync(npgsqlConnection, jobId, "status"));
        }

        /// <summary>
        /// Verifies that a hand-back sent while the machine was offline returns the job to the queue after the lease has ended, without counting the attempt, and that the machine does not take it again at once (DiGi.Node#42).
        /// </summary>
        [MediumSkippableFact]
        public async Task Abandon_LateHandBack_ReturnsToQueue()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, NodeUser nodeUser, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await SilentAsync(npgsqlConnection, "3 minutes");

            // The outbox of the tray sends it with workerAlive false.
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.HandedBack, false, null)).Outcome);
            Assert.Equal($"1,{(int)NodeJobReason.HandedBack},0,t", await JobAsync(npgsqlConnection, jobId, $"status, reason, attempts, handed_back_node_id = '{nodeId}' AND handed_back_at IS NOT NULL AND interrupted_at IS NULL"));
            Assert.Null((await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.HandedBack, false, null)).Outcome);

            // Another machine takes it at once, and the old message no longer applies.
            Guid nodeId_Other = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Assert.Equal(jobId, (await ClaimAsync(npgsqlConnection, nodeId_Other, testUserDirectory)).NodeJob!.Id);
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.HandedBack, false, null)).Outcome);
        }

        /// <summary>
        /// Verifies that the result of an interrupted job is kept.
        /// </summary>
        [MediumSkippableFact]
        public async Task Complete_WhileInterrupted_Succeeds()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await SilentAsync(npgsqlConnection, "3 minutes");

            Assert.Equal(NodeJobStatus.Succeeded, (await CompleteAsync(npgsqlConnection, nodeId, jobId, claimId)).NodeJob!.Status);
        }

        /// <summary>
        /// Verifies that the result of an earlier claim is kept while another machine runs the job, which is then told to stop.
        /// </summary>
        [MediumSkippableFact]
        public async Task Complete_FromEarlierClaim_StopsTheNewOne()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, NodeUser nodeUser, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            (Guid nodeId_Other, Guid claimId_Other) = await MoveNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, jobId);

            Assert.Equal(NodeJobStatus.Succeeded, (await CompleteAsync(npgsqlConnection, nodeId, jobId, claimId)).NodeJob!.Status);

            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId_Other, jobId, claimId_Other, 1, null, null, null, null, null, 0);
            Assert.True(nodeTransitionResult.Cancel);
            Assert.Equal(NodeJobReason.CompletedElsewhere, nodeTransitionResult.NodeJobReason);
        }

        /// <summary>
        /// Verifies that a repeated result is accepted as already stored.
        /// </summary>
        [MediumSkippableFact]
        public async Task Complete_Repeated_Accepted()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await CompleteAsync(npgsqlConnection, nodeId, jobId, claimId);

            Assert.Equal(NodeTransitionOutcome.Repeated, (await CompleteAsync(npgsqlConnection, nodeId, jobId, claimId)).Outcome);
        }

        /// <summary>
        /// Verifies that the result of a job expired six days ago is kept and marked as late.
        /// </summary>
        [MediumSkippableFact]
        public async Task Complete_ExpiredWithinSevenDays_FinishedLate()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync(false);
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.NodeExit, false, null);
            await SilentAsync(npgsqlConnection, "6 days");

            NodeTransitionResult nodeTransitionResult = await CompleteAsync(npgsqlConnection, nodeId, jobId, claimId);

            Assert.Equal(NodeJobStatus.Succeeded, nodeTransitionResult.NodeJob!.Status);
            Assert.True(nodeTransitionResult.NodeJob.FinishedLate);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobFinishedLate));
        }

        /// <summary>
        /// Verifies that the result of a job expired eight days ago is refused.
        /// </summary>
        [MediumSkippableFact]
        public async Task Complete_ExpiredAfterSevenDays_Conflict()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync(false);
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.NodeExit, false, null);
            await SilentAsync(npgsqlConnection, "8 days");

            Assert.Equal(NodeTransitionOutcome.Conflict, (await CompleteAsync(npgsqlConnection, nodeId, jobId, claimId)).Outcome);
        }

        /// <summary>
        /// Verifies that a late result without its output leaves the job alone while it waits in the queue and while another machine runs it, and that the run of that machine still counts (DiGi.Node#44).
        /// </summary>
        [MediumSkippableFact]
        public async Task Complete_LateWithoutOutput_LeavesTheJob()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await MapTestWorkflowAsync(npgsqlConnection, nodeUser);
            NodeJob nodeJob = (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!;
            Guid claimId = nodeJob.ClaimId!.Value;
            await npgsqlConnection.StartNodeJobAsync(nodeId, nodeJob.Id, claimId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 12 WHERE status = 1;");

            await SilentAsync(npgsqlConnection, "3 minutes");
            await SilentAsync(npgsqlConnection, "11 minutes");
            Assert.Equal(NodeTransitionOutcome.Conflict, (await CompleteAsync(npgsqlConnection, nodeId, nodeJob.Id, claimId)).Outcome);
            Assert.Equal("1", await JobAsync(npgsqlConnection, nodeJob.Id, "status"));

            Guid nodeId_New = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            NodeJob nodeJob_New = (await ClaimAsync(npgsqlConnection, nodeId_New, testUserDirectory)).NodeJob!;
            Assert.Equal(nodeJob.Id, nodeJob_New.Id);
            await npgsqlConnection.StartNodeJobAsync(nodeId_New, nodeJob.Id, nodeJob_New.ClaimId!.Value);
            Assert.Equal(NodeTransitionOutcome.Conflict, (await CompleteAsync(npgsqlConnection, nodeId, nodeJob.Id, claimId)).Outcome);
            Assert.Equal("3,0,t", await JobAsync(npgsqlConnection, nodeJob.Id, $"status, reason, claim_id = '{nodeJob_New.ClaimId}'"));

            // The claim that holds the job answers for its outputs, as before.
            Assert.Equal(NodeTransitionOutcome.Done, (await CompleteAsync(npgsqlConnection, nodeId_New, nodeJob.Id, nodeJob_New.ClaimId.Value)).Outcome);
            Assert.Equal($"11,{(int)NodeJobReason.OutputMismatch}", await JobAsync(npgsqlConnection, nodeJob.Id, "status, reason"));
        }

        /// <summary>
        /// Verifies that a job the machine may still take back keeps its part of the budget, so an outage never leads to more than the budget, and that the machine is free again when the window has ended (DiGi.Node#43).
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_InterruptedJob_KeepsItsReservation()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.large", memoryMiB: 20480));
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid claimId = (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.ClaimId!.Value;
            await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, claimId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET reserved_threads = 4;");
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            await SilentAsync(npgsqlConnection, "3 minutes");
            Assert.Equal("5", await JobAsync(npgsqlConnection, jobId, "status"));
            Assert.False(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild));
            Assert.Null((await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob);

            // What fits beside it is still given out.
            Guid jobId_Small = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection));
            Assert.True(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild));
            Assert.Equal(jobId_Small, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);

            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.ResumeNodeJobAsync(nodeId, jobId, claimId, true, "resumed")).Outcome);
            Assert.Equal("24576,16", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', sum(reserved_memory_mib), sum(reserved_threads)) FROM {TableName.Job} WHERE claimed_node_id = '{nodeId}' AND status IN (2, 3, 4)"));

            await SilentAsync(npgsqlConnection, "3 minutes");
            await SilentAsync(npgsqlConnection, "11 minutes");
            Assert.True(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild));
        }

        /// <summary>
        /// Verifies that the result of a canceled job is refused.
        /// </summary>
        [MediumSkippableFact]
        public async Task Complete_Canceled_Conflict()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, NodeUser nodeUser, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await npgsqlConnection.CancelNodeJobAsync(jobId, nodeUser.UserId, null);
            await npgsqlConnection.AcknowledgeNodeJobCancellationAsync(nodeId, jobId, claimId, NodeJobReason.Undefined, null);

            Assert.Equal(NodeTransitionOutcome.Conflict, (await CompleteAsync(npgsqlConnection, nodeId, jobId, claimId)).Outcome);
        }

        /// <summary>
        /// Verifies that after a ten minute outage of the server no job is interrupted and no event is written.
        /// </summary>
        [MediumSkippableFact]
        public async Task Outage_InGrace_NothingInterrupted()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, NodeUser nodeUser, _, Guid jobId, _) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET claimed_at = now() - interval '10 minutes'; DELETE FROM {TableName.Event};");
            NodeStartupGrace nodeStartupGrace = new();

            await npgsqlConnection.SweepNodeJobsAsync(null, nodeStartupGrace);

            Assert.Equal(NodeJobStatus.Running, (await npgsqlConnection.NodeJobAsync(jobId, nodeUser.UserId, nodeStartupGrace.EndsAt))!.Status);
            Assert.Equal("3", await JobAsync(npgsqlConnection, jobId, "status"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event));
        }

        /// <summary>
        /// Verifies that a machine that stays silent is found after the grace.
        /// </summary>
        [MediumSkippableFact]
        public async Task Outage_AfterGrace_SilentMachineFound()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, _, Guid jobId, _) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET claimed_at = now() - interval '10 minutes';");
            NodeStartupGrace nodeStartupGrace = new(TimeSpan.FromMilliseconds(1));
            await Task.Delay(20);

            await npgsqlConnection.SweepNodeJobsAsync(null, nodeStartupGrace);

            Assert.False(nodeStartupGrace.IsActive);
            Assert.Equal("5", await JobAsync(npgsqlConnection, jobId, "status"));
        }

        /// <summary>
        /// Verifies that a checkpoint with an older sequence number is ignored.
        /// </summary>
        [MediumSkippableFact]
        public async Task Progress_OlderCheckpoint_Ignored()
        {
            (NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory, _, Guid nodeId, Guid jobId, Guid claimId) = await RunningNodeJobAsync();
            await using NpgsqlConnection npgsqlConnection_Used = npgsqlConnection;
            await using TestUserDirectory testUserDirectory_Used = testUserDirectory;

            await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId, jobId, claimId, 2, null, null, null, null, "{\"tile\": 3}", 1);

            Assert.Equal("2,7", await JobAsync(npgsqlConnection, jobId, "checkpoint_seq, checkpoint ->> 'tile'"));
        }
    }
}
