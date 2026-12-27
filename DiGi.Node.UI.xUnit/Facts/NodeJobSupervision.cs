using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A claimed job is started, reports, and ends: its result is on disk before the first complete is posted, every transition is applied once, and the journal, the claim and the job folder are removed once the server took it.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_ResultIsOnDiskBeforeTheFirstPost()
        {
            await using NodeJobHarness nodeJobHarness = new();
            bool? onDisk = null;
            nodeJobHarness.Server.Arriving = x =>
            {
                if (x.Verb == "complete")
                {
                    onDisk ??= File.Exists(nodeJobHarness.OutboxPath(x.JobId)) && File.ReadAllText(nodeJobHarness.OutboxPath(x.JobId)).Contains("done", StringComparison.Ordinal);
                }
            };

            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            Assert.Null(fakeNodeWorker.CheckpointJson);
            Assert.Equal([new NodeHeldJob(fakeNodeJob.Id, fakeNodeJob.ClaimId).JobId], nodeJobHarness.Manager.HeldJobs().Select(x => x.JobId));
            Assert.True(File.Exists(nodeJobHarness.JournalPath));
            string directory_Job = new NodeJobStore(nodeJobHarness.DirectoryPath).JobDirectory(fakeNodeJob.Id);
            Assert.True(Directory.Exists(directory_Job));

            fakeNodeWorker.Complete();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded && !nodeJobHarness.Manager.IsRunning);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Manager.HeldJobs().Count == 0);

            Assert.True(onDisk);
            Assert.Equal("{\"done\":1}", fakeNodeJob.ResultJson);
            Assert.Equal(1, fakeNodeJob.AppliedCount("start"));
            Assert.Equal(1, fakeNodeJob.AppliedCount("complete"));
            Assert.False(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
            Assert.Empty(new NodeJobStore(nodeJobHarness.DirectoryPath).Entries());
            Assert.False(Directory.Exists(directory_Job));
            Assert.True(fakeNodeWorker.IsDisposed);
            Assert.False(nodeJobHarness.RunTurn.IsHeld);
        }

        /// <summary>
        /// The preparation of a job sees the token of every renewal: each one replaces the token on the server, and one whose answer was lost is made up for by the next.
        /// </summary>
        [Fact]
        public async Task NodeJobSupervision_TokenFollowsTheRenewals()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.PrepareGate = new TaskCompletionSource();
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Tokens.ContainsKey(fakeNodeJob.Id));
            NodeJobToken nodeJobToken = nodeJobHarness.Host.Tokens[fakeNodeJob.Id];
            string token_Claim = await nodeJobToken.GetAsync(null);
            Assert.StartsWith("digi_job_", token_Claim, StringComparison.Ordinal);

            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Lose);
            Task<string> task = nodeJobToken.GetAsync(token_Claim);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("progress").Count == 1);
            Assert.NotEqual(token_Claim, fakeNodeJob.Token);
            Assert.False(task.IsCompleted);

            await nodeJobHarness.UntilAsync(() => task.IsCompleted);
            Assert.Equal(fakeNodeJob.Token, await task);
        }

        /// <summary>
        /// A job dropped while its inputs are still being written leaves no folder behind: what the preparation held is deleted when it ends.
        /// </summary>
        [Fact]
        public async Task NodeJobSupervision_DropWhilePreparing()
        {
            await using NodeJobHarness nodeJobHarness = new();
            TaskCompletionSource taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeJobHarness.Host.Preparing = async directory =>
            {
                using FileStream fileStream = new(Path.Combine(directory, "a.partial"), FileMode.Create, FileAccess.Write, FileShare.None);
                await taskCompletionSource.Task;
            };
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            string directory_Job = new NodeJobStore(nodeJobHarness.DirectoryPath).JobDirectory(fakeNodeJob.Id);
            await nodeJobHarness.UntilAsync(() => File.Exists(Path.Combine(directory_Job, "a.partial")));

            // The server gave the job to another machine.
            fakeNodeJob.ClaimId = Guid.NewGuid();
            await nodeJobHarness.UntilAsync(() => !nodeJobHarness.Manager.IsRunning);
            Assert.True(Directory.Exists(directory_Job));

            taskCompletionSource.SetResult();
            await UntilAsync(() => !Directory.Exists(directory_Job));
        }

        /// <summary>
        /// Five renewals in a row are lost, some before the server and some after it took them: the lease never ends, the worker is kept under the same claim and nothing has to be resumed.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_FiveLostRenewalsKeepTheLease()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            Guid claimId = fakeNodeJob.ClaimId;
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("progress").Any(x => x.Status == 200));

            int count = nodeJobHarness.Server.Of("progress").Count;
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Drop);
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Lose);
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Drop);
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Lose);
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Drop);

            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("progress").Count >= count + 6 && nodeJobHarness.Server.Of("progress")[^1].Status == 200, seconds: 118);
            await nodeJobHarness.AdvanceAsync(30);

            Assert.Equal(0, fakeNodeJob.LeaseExpiries);
            Assert.Equal(NodeJobStatus.Running, fakeNodeJob.Status);
            Assert.Equal(claimId, fakeNodeJob.ClaimId);
            Assert.False(fakeNodeWorker.IsKilled);
            Assert.Equal(0, fakeNodeWorker.Cancels);
            Assert.Empty(nodeJobHarness.Server.Of("resume"));
            Assert.Single(nodeJobHarness.Host.Workers);
            Assert.False(Assert.Single(nodeJobHarness.Manager.Jobs()).IsOffline);
            Assert.Equal(1, fakeNodeJob.AppliedCount("claim"));
            Assert.Equal(1, fakeNodeJob.AppliedCount("start"));
        }

        /// <summary>
        /// The answers of start and complete are lost after the server committed: both are sent again and applied once.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_LostAnswersOfStartAndCompleteApplyOnce()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Server.Fault("start", FakeNodeFault.Lose);
            nodeJobHarness.Server.Fault("complete", FakeNodeFault.Lose, 2);

            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("start").Count == 2);
            fakeNodeWorker.Complete();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("complete").Any(x => x.Status == 200) && !File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
            await nodeJobHarness.AdvanceAsync(10);

            Assert.Equal(3, nodeJobHarness.Server.Of("complete").Count);
            Assert.Equal(1, fakeNodeJob.AppliedCount("start"));
            Assert.Equal(1, fakeNodeJob.AppliedCount("complete"));
            Assert.Single(nodeJobHarness.Host.Workers);
            Assert.False(File.Exists(nodeJobHarness.RejectedPath(fakeNodeJob.Id)));
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
        }

        /// <summary>
        /// The server cannot be reached for longer than the lease: the worker goes on, the job shows as offline, and once the connection is back the refused report is followed by a resume with the live worker under the same claim.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_OutageLongerThanTheLeaseIsResumedWithTheLiveWorker()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            Guid claimId = fakeNodeJob.ClaimId;
            fakeNodeWorker.Report(35, 100);

            nodeJobHarness.Server.Offline = true;
            await nodeJobHarness.AdvanceAsync(150);
            Assert.False(fakeNodeWorker.IsKilled);
            Assert.True(Assert.Single(nodeJobHarness.Manager.Jobs()).IsOffline);

            nodeJobHarness.Server.Offline = false;
            nodeJobHarness.Manager.Wake();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Running && nodeJobHarness.ResumedTexts.Count > 0, seconds: 30);

            Assert.Equal(claimId, fakeNodeJob.ClaimId);
            Assert.Equal(1, fakeNodeJob.LeaseExpiries);
            Assert.Equal(1, fakeNodeJob.AppliedCount("resume"));
            Assert.True(new NodeJobResumeRequest(nodeJobHarness.Server.Of("resume")[0].Body).WorkerAlive);
            Assert.Equal("Resumed 'SolveTask' from 35 %", Assert.Single(nodeJobHarness.ResumedTexts));
            Assert.Single(nodeJobHarness.Host.Workers);
            Assert.False(fakeNodeWorker.IsKilled);
        }

        /// <summary>
        /// After an outage longer than the lease nothing is claimed before the job with the live worker is taken back, because the server may count its part of the machine as free (DiGi.Node#43).
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_NothingIsClaimedBeforeTheResumeAfterAnOutage()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, _) = await nodeJobHarness.RunJobAsync();
            int claimCount = nodeJobHarness.Server.Of("claim").Count;

            nodeJobHarness.Server.Offline = true;
            await nodeJobHarness.AdvanceAsync(150);
            nodeJobHarness.Server.Offer();
            nodeJobHarness.Server.Fault("resume", FakeNodeFault.Refuse, 3, 503);
            nodeJobHarness.Server.Offline = false;
            nodeJobHarness.Offer();
            nodeJobHarness.Manager.Wake();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Workers.Count == 2, seconds: 60);

            Assert.Equal(1, fakeNodeJob.AppliedCount("resume"));
            Assert.Equal(4, nodeJobHarness.Server.Of("resume").Count);
            // The order of arrival, because the clock of the harness can stand still between two requests.
            List<string> verbs = nodeJobHarness.Server.Verbs();
            Assert.Equal(claimCount, verbs.Take(verbs.LastIndexOf("resume")).Count(x => x == "claim"));
        }

        /// <summary>
        /// A worker is kept without the server only until the server can no longer take the job back (lease and resume limit after the last renewal); then it is killed and the job forgotten.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_WorkerIsKilledOnceTheJobCannotBeResumed()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync(x => x.ResumeLimitSeconds = 60);
            nodeJobHarness.Server.Offline = true;

            await nodeJobHarness.AdvanceAsync(150);
            Assert.False(fakeNodeWorker.IsKilled);

            await nodeJobHarness.UntilAsync(() => fakeNodeWorker.IsKilled, seconds: 40);
            await nodeJobHarness.UntilAsync(() => !nodeJobHarness.Manager.IsRunning);
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
            Assert.False(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
        }

        /// <summary>
        /// The server says the job went elsewhere: resume and report are refused, the worker is killed and the job released.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_JobThatWentElsewhereIsGivenUp()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

            fakeNodeJob.ClaimId = Guid.NewGuid();
            await nodeJobHarness.UntilAsync(() => fakeNodeWorker.IsKilled && !nodeJobHarness.Manager.IsRunning, seconds: 40);

            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
            Assert.Empty(nodeJobHarness.Server.Of("fail"));
            Assert.Empty(nodeJobHarness.Server.Of("canceled"));
        }

        /// <summary>
        /// A cancel told by the heartbeat gives the worker 10 seconds, kills it then and reports the job canceled once.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_CancelGivesTenSecondsThenKills()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

            DateTimeOffset canceledAt = nodeJobHarness.Clock.GetUtcNow();
            fakeNodeJob.Status = NodeJobStatus.CancelRequested;
            fakeNodeJob.Reason = NodeJobReason.User;
            nodeJobHarness.Offer(false, new NodeJobCancellation(fakeNodeJob.Id, NodeJobReason.User));
            await nodeJobHarness.SettleAsync();
            Assert.Equal(1, fakeNodeWorker.Cancels);
            Assert.True(Assert.Single(nodeJobHarness.Manager.Jobs()).IsStopping);

            await nodeJobHarness.AdvanceAsync(9);
            Assert.False(fakeNodeWorker.IsKilled);

            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Canceled && !nodeJobHarness.Manager.IsRunning, seconds: 20);
            Assert.InRange((fakeNodeWorker.KilledAt!.Value - canceledAt).TotalSeconds, 10, 12);
            Assert.Equal(NodeJobReason.User, new NodeJobCanceledRequest(Assert.Single(nodeJobHarness.Server.Of("canceled")).Body).Reason);
            Assert.Equal(1, fakeNodeJob.AppliedCount("canceled"));
        }

        /// <summary>
        /// A cancel told by a progress answer: a worker that stops by itself is not killed.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_CancelFromProgressOfAWorkerThatStopsItself()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.Configure = x => x.CompletesOnCancel = true;
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

            fakeNodeJob.Status = NodeJobStatus.CancelRequested;
            fakeNodeJob.Reason = NodeJobReason.NodeOwner;
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Canceled, seconds: 40);

            Assert.False(fakeNodeWorker.IsKilled);
            Assert.Equal(1, fakeNodeWorker.Cancels);
            Assert.Equal(NodeJobReason.NodeOwner, fakeNodeJob.Reason);
        }

        /// <summary>
        /// An operator's stop kills at once, also when a gentler cancel already waits.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_StoppedByOperatorKillsAtOnce()
        {
            await StoppedByOperatorAsync(false);
            await StoppedByOperatorAsync(true);
        }

        private static async Task StoppedByOperatorAsync(bool cancelFirst)
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

            if (cancelFirst)
            {
                nodeJobHarness.Offer(false, new NodeJobCancellation(fakeNodeJob.Id, NodeJobReason.User));
                await nodeJobHarness.SettleAsync();
                Assert.False(fakeNodeWorker.IsKilled);
            }

            DateTimeOffset now = nodeJobHarness.Clock.GetUtcNow();
            nodeJobHarness.Offer(false, new NodeJobCancellation(fakeNodeJob.Id, NodeJobReason.StoppedByOperator));
            Assert.True(fakeNodeWorker.IsKilled);
            Assert.Equal(now, fakeNodeWorker.KilledAt);
            Assert.Equal(cancelFirst ? 1 : 0, fakeNodeWorker.Cancels);

            await nodeJobHarness.UntilAsync(() => !nodeJobHarness.Manager.IsRunning && nodeJobHarness.Server.Of("canceled").Count == 1, seconds: 10);
            Assert.Equal(NodeJobReason.StoppedByOperator, new NodeJobCanceledRequest(nodeJobHarness.Server.Of("canceled")[0].Body).Reason);
        }

        /// <summary>
        /// A cancel at the machine reports AtMachine; a job that is not held cannot be canceled.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_CancelAtTheMachine()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.Configure = x => x.CompletesOnCancel = true;
            (FakeNodeJob fakeNodeJob, _) = await nodeJobHarness.RunJobAsync();

            Assert.False(nodeJobHarness.Manager.Cancel(Guid.NewGuid()));
            Assert.False(nodeJobHarness.Manager.HandBack(Guid.NewGuid()));
            Assert.True(nodeJobHarness.Manager.Cancel(fakeNodeJob.Id));

            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Canceled);
            Assert.Equal(NodeJobReason.AtMachine, fakeNodeJob.Reason);
        }

        /// <summary>
        /// A hand back sends the newest checkpoint with a last progress and then abandons with HandedBack, so the job is queued again.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_HandBackSendsTheCheckpointFirst()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.Configure = x => x.CompletesOnCancel = true;
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("progress").Count > 0, seconds: 30);

            fakeNodeWorker.Report(1, 4, null, null, "{\"tile\":1}");
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.CheckpointJson == "{\"tile\":1}", seconds: 80);

            // The newest one is younger than the checkpoint interval and is still sent.
            fakeNodeWorker.Report(2, 4, null, null, "{\"tile\":2}");
            Assert.True(nodeJobHarness.Manager.HandBack(fakeNodeJob.Id));
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Queued && !nodeJobHarness.Manager.IsRunning, seconds: 20);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Manager.HeldJobs().Count == 0);

            Assert.Equal("{\"tile\":2}", fakeNodeJob.CheckpointJson);
            List<string> verbs = nodeJobHarness.Server.Verbs();
            Assert.True(verbs.LastIndexOf("progress") < verbs.IndexOf("abandon"));
            NodeJobAbandonRequest nodeJobAbandonRequest = new(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body);
            Assert.Equal(NodeJobReason.HandedBack, nodeJobAbandonRequest.Reason);
            Assert.False(nodeJobAbandonRequest.WorkerAlive);
        }

        /// <summary>
        /// A result finished while the job was being stopped is still delivered, except after an operator's stop.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_ResultFinishedWhileStopping()
        {
            await ResultFinishedWhileStoppingAsync(NodeJobReason.User, "complete");
            await ResultFinishedWhileStoppingAsync(NodeJobReason.StoppedByOperator, "canceled");
        }

        private static async Task ResultFinishedWhileStoppingAsync(NodeJobReason nodeJobReason, string verb)
        {
            await using NodeJobHarness nodeJobHarness = new();

            // The worker does not die at once, so the result it finishes comes after the stop.
            nodeJobHarness.Host.Configure = x => x.CompletesOnKill = false;
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            nodeJobHarness.Offer(false, new NodeJobCancellation(fakeNodeJob.Id, nodeJobReason));
            fakeNodeWorker.Complete();

            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of(verb).Count == 1, seconds: 10);
            Assert.Empty(nodeJobHarness.Server.Of(verb == "complete" ? "canceled" : "complete"));
        }

        /// <summary>
        /// A job whose result came from another claim is released without any report.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_CompletedElsewhereIsNotReported()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.Configure = x => x.CompletesOnCancel = true;
            (FakeNodeJob fakeNodeJob, _) = await nodeJobHarness.RunJobAsync();

            nodeJobHarness.Offer(false, new NodeJobCancellation(fakeNodeJob.Id, NodeJobReason.CompletedElsewhere));
            await nodeJobHarness.UntilAsync(() => !nodeJobHarness.Manager.IsRunning && nodeJobHarness.Manager.HeldJobs().Count == 0, seconds: 10);
            await nodeJobHarness.AdvanceAsync(5);

            Assert.Empty(nodeJobHarness.Server.Of("canceled"));
            Assert.Empty(nodeJobHarness.Server.Of("complete"));
            Assert.Empty(nodeJobHarness.Server.Of("fail"));
            Assert.False(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
        }

        /// <summary>
        /// A package that cannot be prepared and a worker that does not start end the job as failed.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_JobThatCannotStartFails()
        {
            await JobThatCannotStartAsync(false);
            await JobThatCannotStartAsync(true);
        }

        private static async Task JobThatCannotStartAsync(bool startsNothing)
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.StartsNothing = startsNothing;
            nodeJobHarness.Host.PrepareOutcome = startsNothing ? null : new NodeWorkerOutcome(NodeOutboxKind.Fail, NodeJobReason.PackageRejected, null, "Signature", "Refused.", null);

            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Failed, seconds: 20);

            Assert.Equal(startsNothing ? NodeJobReason.Crash : NodeJobReason.PackageRejected, fakeNodeJob.Reason);
            Assert.Empty(nodeJobHarness.Host.Workers);
            Assert.Equal(startsNothing ? 1 : 0, fakeNodeJob.AppliedCount("start"));
        }

        /// <summary>
        /// A job canceled while its package is prepared ends as canceled and no worker starts.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_CancelDuringPreparation()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.PrepareGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Equal(NodeJobStatus.Claimed, fakeNodeJob.Status);

            nodeJobHarness.Offer(false, new NodeJobCancellation(fakeNodeJob.Id, NodeJobReason.User));
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Canceled, seconds: 20);

            Assert.Empty(nodeJobHarness.Host.Workers);
            Assert.Empty(nodeJobHarness.Server.Of("start"));
        }

        /// <summary>
        /// Log lines go out at most 20 a report, in order; lines and a checkpoint of a report that did not get through are sent again.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_ReportsAreRepeatedAfterAFailure()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            await nodeJobHarness.AdvanceAsync(3);
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Refuse, 1, 500);

            fakeNodeWorker.Report(5, 10, "half", [.. Enumerable.Range(0, 45).Select(x => "line " + x)], "{\"tile\":7}");
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.LogLines.Count >= 45 && fakeNodeJob.CheckpointJson is not null, seconds: 90);

            Assert.Equal(Enumerable.Range(0, 45).Select(x => "line " + x), fakeNodeJob.LogLines);
            Assert.All(nodeJobHarness.Server.Of("progress"), x => Assert.True((new NodeJobProgressRequest(x.Body).LogLines?.Count ?? 0) <= 20));
            Assert.Equal("{\"tile\":7}", fakeNodeJob.CheckpointJson);
            List<int> seqs = [.. nodeJobHarness.Server.Of("progress").Select(x => new NodeJobProgressRequest(x.Body).Seq)];
            Assert.Equal(seqs.Order(), seqs);
            Assert.Equal(seqs.Count, seqs.Distinct().Count());
        }

        /// <summary>
        /// A machine removed from the account ends its jobs without any report.
        /// </summary>
        [MediumFact]
        public async Task NodeJobSupervision_DropReportsNothing()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            int count = nodeJobHarness.Server.Requests.Count;

            nodeJobHarness.Manager.Drop();
            await nodeJobHarness.SettleAsync();
            await nodeJobHarness.AdvanceAsync(3);

            Assert.True(fakeNodeWorker.IsKilled);
            Assert.False(nodeJobHarness.Manager.IsRunning);
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
            Assert.False(nodeJobHarness.RunTurn.IsHeld);
            Assert.False(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
            Assert.Equal(count, nodeJobHarness.Server.Requests.Count);
        }
    }
}