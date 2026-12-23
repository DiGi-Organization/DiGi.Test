using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Sleep gives the job up with the live worker, which is kept; waking resumes it at once under the same claim.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_SleepAndWakeKeepTheWorker()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            Guid claimId = fakeNodeJob.ClaimId;

            await nodeJobHarness.Manager.SuspendAsync();
            NodeJobAbandonRequest nodeJobAbandonRequest = new(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body);
            Assert.Equal(NodeJobReason.Sleep, nodeJobAbandonRequest.Reason);
            Assert.True(nodeJobAbandonRequest.WorkerAlive);
            Assert.False(fakeNodeWorker.IsKilled);
            Assert.Equal(NodeJobStatus.Interrupted, fakeNodeJob.Status);

            // The computer sleeps for an hour.
            nodeJobHarness.Clock.Advance(TimeSpan.FromHours(1));
            nodeJobHarness.Manager.Wake();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Running, seconds: 3);
            await nodeJobHarness.SettleAsync();

            Assert.True(new NodeJobResumeRequest(Assert.Single(nodeJobHarness.Server.Of("resume")).Body).WorkerAlive);
            Assert.Equal(claimId, fakeNodeJob.ClaimId);
            Assert.Single(nodeJobHarness.Host.Workers);
            Assert.False(fakeNodeWorker.IsKilled);
            Assert.False(Assert.Single(nodeJobHarness.Manager.Jobs()).IsOffline);
            Assert.Equal("Resumed 'SolveTask'", Assert.Single(nodeJobHarness.ResumedTexts));
        }

        /// <summary>
        /// The job was taken by another machine during the sleep: the frozen worker is killed and the job released.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_JobTakenDuringSleepIsDropped()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

            await nodeJobHarness.Manager.SuspendAsync();
            fakeNodeJob.ClaimId = Guid.NewGuid();
            fakeNodeJob.Status = NodeJobStatus.Running;
            nodeJobHarness.Clock.Advance(TimeSpan.FromHours(1));
            nodeJobHarness.Manager.Wake();
            await nodeJobHarness.UntilAsync(() => fakeNodeWorker.IsKilled && !nodeJobHarness.Manager.IsRunning, seconds: 10);

            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
        }

        /// <summary>
        /// A server that does not answer holds sleep and shutdown for 2 seconds and no longer.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_SilentServerHoldsForTwoSecondsOnly()
        {
            await using (NodeJobHarness nodeJobHarness = new())
            {
                (FakeNodeJob _, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
                nodeJobHarness.Server.Fault("abandon", FakeNodeFault.Hang);

                Task task = Task.Run(() => nodeJobHarness.Manager.SuspendAsync());
                await nodeJobHarness.SettleAsync();
                nodeJobHarness.Clock.Advance(TimeSpan.FromSeconds(1));
                await nodeJobHarness.SettleAsync();
                Assert.False(task.IsCompleted);
                nodeJobHarness.Clock.Advance(TimeSpan.FromSeconds(1));
                await task.WaitAsync(TimeSpan.FromSeconds(3));

                Assert.False(fakeNodeWorker.IsKilled);
            }

            await using (NodeJobHarness nodeJobHarness = new())
            {
                (FakeNodeJob _, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
                nodeJobHarness.Server.Fault("abandon", FakeNodeFault.Hang);

                Task task = Task.Run(() => nodeJobHarness.Manager.ShutdownAsync(NodeJobReason.Shutdown));
                await nodeJobHarness.SettleAsync();
                nodeJobHarness.Clock.Advance(Timing.Abandon);
                await task.WaitAsync(TimeSpan.FromSeconds(3));

                Assert.True(fakeNodeWorker.IsKilled);
                Assert.Single(nodeJobHarness.Manager.HeldJobs());
            }
        }

        /// <summary>
        /// A shutdown abandons without the worker and kills it, keeps the journal, claims nothing afterwards, and the next start takes the job back.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ShutdownKeepsTheJobForTheNextStart()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            nodeJobHarness.Server.Offer();
            int claims = nodeJobHarness.Server.Of("claim").Count;

            await nodeJobHarness.Manager.ShutdownAsync(NodeJobReason.Shutdown);

            Assert.True(fakeNodeWorker.IsKilled);
            NodeJobAbandonRequest nodeJobAbandonRequest = new(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body);
            Assert.Equal(NodeJobReason.Shutdown, nodeJobAbandonRequest.Reason);
            Assert.False(nodeJobAbandonRequest.WorkerAlive);
            Assert.False(nodeJobHarness.RunTurn.IsHeld);
            Assert.Equal(fakeNodeJob.Id, Assert.Single(nodeJobHarness.Manager.HeldJobs()).JobId);

            nodeJobHarness.Offer();
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Equal(claims, nodeJobHarness.Server.Of("claim").Count);
            Assert.Empty(nodeJobHarness.Server.Of("resume"));
            Assert.Empty(nodeJobHarness.Server.Of("fail"));
            Assert.False(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));

            nodeJobHarness.Restart();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Workers.Count == 2);
            Assert.Equal(fakeNodeJob.Id, nodeJobHarness.Host.Workers[1].JobId);
            Assert.Equal(2, fakeNodeJob.Attempts);
        }

        /// <summary>
        /// A job that may not run again ends with a shutdown: the machine forgets it.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ShutdownOfAJobThatMayNotRunAgain()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync(x => x.Idempotent = false);
            Assert.True(nodeJobHarness.Manager.HasUnrestartableJob);

            await nodeJobHarness.Manager.ShutdownAsync(NodeJobReason.Shutdown);

            Assert.True(fakeNodeWorker.IsKilled);
            Assert.Equal(NodeJobStatus.Expired, fakeNodeJob.Status);
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
        }

        /// <summary>
        /// A job that had just finished when the shutdown came is not given up: its result is on disk and delivered now or at the next start.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ShutdownKeepsAFinishedResult()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

            fakeNodeWorker.Complete();
            Task task = Task.Run(() => nodeJobHarness.Manager.ShutdownAsync(NodeJobReason.Shutdown));
            await nodeJobHarness.UntilAsync(() => task.IsCompleted, seconds: 10, tick: false);
            await task;

            Assert.Empty(nodeJobHarness.Server.Of("abandon"));
            Assert.True(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)) || fakeNodeJob.Status == NodeJobStatus.Succeeded);

            nodeJobHarness.Restart();
            await nodeJobHarness.TickAsync();
            Assert.Equal(NodeJobStatus.Succeeded, fakeNodeJob.Status);
            Assert.Equal(1, fakeNodeJob.AppliedCount("complete"));
            Assert.Empty(nodeJobHarness.Server.Of("resume"));
        }

        /// <summary>
        /// A finished result is in the outbox while a progress report still waits for its answer.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ResultIsWrittenBeforeAHangingReportEnds()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Hang);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("progress").Count == 1, seconds: 30);

            fakeNodeWorker.Complete();

            // The write to the disk is no request the harness waits for.
            await nodeJobHarness.UntilAsync(() => File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)), seconds: 3, tick: false);
            Assert.Equal(0, Assert.Single(nodeJobHarness.Server.Of("progress")).Status);
        }

        /// <summary>
        /// A claim that answers after a shutdown or after an exit with cancel starts no worker: the job is given back, and stays with this computer while the server holds it as interrupted.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_LateClaimStartsNoWorker()
        {
            foreach (bool isExit in new[] { false, true })
            {
                await using NodeJobHarness nodeJobHarness = new();
                FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
                TaskCompletionSource taskCompletionSource = nodeJobHarness.Server.Hold("claim");
                nodeJobHarness.Offer();
                await nodeJobHarness.TickAsync();

                Task task = Task.Run(() => isExit ? nodeJobHarness.Manager.CancelAllAsync() : nodeJobHarness.Manager.ShutdownAsync(NodeJobReason.Shutdown));
                await nodeJobHarness.SettleAsync();
                taskCompletionSource.SetResult();
                await nodeJobHarness.UntilAsync(() => task.IsCompleted, seconds: 40, tick: false);
                await task;
                await nodeJobHarness.SettleAsync();

                Assert.Empty(nodeJobHarness.Host.Workers);
                Assert.Empty(nodeJobHarness.Server.Of("start"));
                Assert.Equal(fakeNodeJob.ClaimId, new NodeJobAbandonRequest(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body).ClaimId);
                Assert.Empty(nodeJobHarness.Server.Of("canceled"));
                Assert.Equal(NodeJobStatus.Interrupted, fakeNodeJob.Status);
                Assert.Equal(fakeNodeJob.Id, Assert.Single(nodeJobHarness.Manager.HeldJobs()).JobId);
            }
        }

        /// <summary>
        /// A job canceled at the machine while its resume is on the way starts no worker, and is reported canceled under the claim that holds after the resume.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_CancelWhileTheResumeIsOnTheWay()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            Guid claimId = fakeNodeJob.ClaimId;
            TaskCompletionSource taskCompletionSource = nodeJobHarness.Server.Hold("resume");
            await nodeJobHarness.TickAsync();

            Assert.True(nodeJobHarness.Manager.Cancel(fakeNodeJob.Id));
            taskCompletionSource.SetResult();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Canceled, seconds: 10);
            await nodeJobHarness.AdvanceAsync(2);

            Assert.NotEqual(claimId, fakeNodeJob.ClaimId);
            Assert.Equal(fakeNodeJob.ClaimId, new NodeJobCanceledRequest(Assert.Single(nodeJobHarness.Server.Of("canceled")).Body).ClaimId);
            Assert.Equal(NodeJobReason.AtMachine, fakeNodeJob.Reason);
            Assert.Empty(nodeJobHarness.Host.Workers);
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
        }

        /// <summary>
        /// A shutdown while the resume is on the way starts no worker and gives up the claim that holds after the resume.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ShutdownWhileTheResumeIsOnTheWay()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            TaskCompletionSource taskCompletionSource = nodeJobHarness.Server.Hold("resume");
            await nodeJobHarness.TickAsync();

            Task task = Task.Run(() => nodeJobHarness.Manager.ShutdownAsync(NodeJobReason.Shutdown));
            await nodeJobHarness.SettleAsync();
            taskCompletionSource.SetResult();
            await nodeJobHarness.UntilAsync(() => task.IsCompleted, seconds: 10, tick: false);
            await task;
            await nodeJobHarness.SettleAsync();

            Assert.Empty(nodeJobHarness.Host.Workers);
            Assert.Equal(fakeNodeJob.ClaimId, new NodeJobAbandonRequest(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body).ClaimId);
            Assert.Equal(NodeJobStatus.Interrupted, fakeNodeJob.Status);
        }

        /// <summary>
        /// Exit with cancel while a resume is on the way cancels that job as every other one: the user chose to cancel the jobs, so it must not go back to the queue.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ExitCancelWhileTheResumeIsOnTheWay()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            TaskCompletionSource taskCompletionSource = nodeJobHarness.Server.Hold("resume");
            await nodeJobHarness.TickAsync();

            Task task = Task.Run(() => nodeJobHarness.Manager.CancelAllAsync());
            await nodeJobHarness.SettleAsync();
            taskCompletionSource.SetResult();
            await nodeJobHarness.UntilAsync(() => task.IsCompleted, seconds: 40, tick: false);
            await task;
            await nodeJobHarness.SettleAsync();

            Assert.Empty(nodeJobHarness.Host.Workers);
            Assert.Equal(NodeJobStatus.Canceled, fakeNodeJob.Status);
        }

        /// <summary>
        /// Exit with cancel: the workers get the grace period and are killed, the ends are delivered, the journal is empty and nothing is claimed afterwards.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ExitCancelsEveryJob()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            FakeNodeJob fakeNodeJob_Other = nodeJobHarness.Server.Offer();
            List<FakeNodeWorker> fakeNodeWorkers = await nodeJobHarness.RunJobsAsync(fakeNodeJob, fakeNodeJob_Other);
            nodeJobHarness.Server.Offer();
            int claims = nodeJobHarness.Server.Of("claim").Count;

            Task task = Task.Run(() => nodeJobHarness.Manager.CancelAllAsync());
            await nodeJobHarness.SettleAsync();
            Assert.All(fakeNodeWorkers, x => Assert.Equal(1, x.Cancels));
            await nodeJobHarness.UntilAsync(() => task.IsCompleted, seconds: 30, tick: false);
            await task;

            Assert.All(fakeNodeWorkers, x => Assert.True(x.IsKilled));
            Assert.Equal(NodeJobStatus.Canceled, fakeNodeJob.Status);
            Assert.Equal(NodeJobStatus.Canceled, fakeNodeJob_Other.Status);
            Assert.Equal(NodeJobReason.AtMachine, fakeNodeJob.Reason);
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
            Assert.False(nodeJobHarness.RunTurn.IsHeld);

            nodeJobHarness.Offer();
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Equal(claims, nodeJobHarness.Server.Of("claim").Count);
        }

        /// <summary>
        /// Exit with cancel while the server cannot be reached still ends; the next start delivers the end and does not resume the job.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ExitOfflineDeliversAtTheNextStart()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.Configure = x => x.CompletesOnCancel = true;
            (FakeNodeJob fakeNodeJob, _) = await nodeJobHarness.RunJobAsync();
            nodeJobHarness.Server.Offline = true;

            Task task = Task.Run(() => nodeJobHarness.Manager.CancelAllAsync());
            await nodeJobHarness.UntilAsync(() => task.IsCompleted, seconds: 40, tick: false);
            await task;
            Assert.True(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));

            nodeJobHarness.Server.Offline = false;
            nodeJobHarness.Restart();
            await nodeJobHarness.TickAsync();

            Assert.Equal(NodeJobStatus.Canceled, fakeNodeJob.Status);
            Assert.Empty(nodeJobHarness.Server.Of("resume"));
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
        }

        /// <summary>
        /// Exit with hand back gives the job up with NodeExit and keeps it for the next start.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_ExitWithHandBack()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

            await nodeJobHarness.Manager.ShutdownAsync(NodeJobReason.NodeExit);

            Assert.True(fakeNodeWorker.IsKilled);
            Assert.Equal(NodeJobReason.NodeExit, fakeNodeJob.Reason);
            Assert.Equal(NodeJobStatus.Interrupted, fakeNodeJob.Status);
            Assert.Single(nodeJobHarness.Manager.HeldJobs());
        }

        /// <summary>
        /// An interrupted job without a worker can be canceled at the machine or by the server, and is released when another claim delivered it.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_CancelOfAnInterruptedJob()
        {
            foreach (NodeJobReason nodeJobReason in new[] { NodeJobReason.AtMachine, NodeJobReason.User, NodeJobReason.CompletedElsewhere })
            {
                await using NodeJobHarness nodeJobHarness = new();
                (FakeNodeJob fakeNodeJob, _) = await nodeJobHarness.RunJobAsync();
                nodeJobHarness.Machine.OnBattery = true;
                nodeJobHarness.Machine.Battery = 10;
                await nodeJobHarness.UntilAsync(() => !nodeJobHarness.Manager.IsRunning, seconds: 5);
                Assert.Equal("Interrupted: it continues when this computer can run it again.", Assert.Single(nodeJobHarness.Manager.Jobs()).Message);

                if (nodeJobReason == NodeJobReason.AtMachine)
                {
                    Assert.True(nodeJobHarness.Manager.Cancel(fakeNodeJob.Id));
                }
                else
                {
                    nodeJobHarness.Offer(false, new NodeJobCancellation(fakeNodeJob.Id, nodeJobReason));
                }

                await nodeJobHarness.TickAsync();
                await nodeJobHarness.AdvanceAsync(2);

                Assert.Empty(nodeJobHarness.Manager.HeldJobs());
                if (nodeJobReason == NodeJobReason.CompletedElsewhere)
                {
                    Assert.Empty(nodeJobHarness.Server.Of("canceled"));
                }
                else
                {
                    Assert.Equal(nodeJobReason, new NodeJobCanceledRequest(Assert.Single(nodeJobHarness.Server.Of("canceled")).Body).Reason);
                    Assert.Equal(NodeJobStatus.Canceled, fakeNodeJob.Status);
                }
            }
        }

        /// <summary>
        /// The last report of a hand back that the server finds too soon (429) is repeated 2 seconds later, so the newest checkpoint goes with the job.
        /// </summary>
        [MediumFact]
        public async Task NodeJobInterruption_HandBackRepeatsTheReportAfter429()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.Configure = x => x.CompletesOnCancel = true;
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

            fakeNodeWorker.Report(2, 4, null, null, "{\"tile\":2}");
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Refuse, 2, 429);
            Assert.True(nodeJobHarness.Manager.HandBack(fakeNodeJob.Id));
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Queued && !nodeJobHarness.Manager.IsRunning, seconds: 30);

            Assert.Equal("{\"tile\":2}", fakeNodeJob.CheckpointJson);
            List<FakeNodeRequest> fakeNodeRequests = nodeJobHarness.Server.Of("progress");
            Assert.Equal(3, fakeNodeRequests.Count);
            Assert.True(fakeNodeRequests[2].At - fakeNodeRequests[1].At >= DiGi.Node.Constants.Duration.Progress);
            Assert.Equal(200, fakeNodeRequests[2].Status);
        }
    }
}