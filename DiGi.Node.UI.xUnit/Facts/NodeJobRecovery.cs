using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The start after an unclean stop: the outbox is delivered first, then the job of the journal is resumed with the checkpoint, then what no journal names is deleted; the identity, the settings and the state stay.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_OutboxThenResumeThenCleanup()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness, "{\"tile\":9}");
            FakeNodeJob fakeNodeJob_Finished = ClaimedJob(nodeJobHarness);
            Assert.True(new NodeOutboxStore(nodeJobHarness.DirectoryPath).Write(Completion(fakeNodeJob_Finished, nodeJobHarness)));

            string directoryPath = nodeJobHarness.DirectoryPath;
            string directory_Job = new NodeJobStore(directoryPath).JobDirectory(fakeNodeJob.Id);
            string[] paths_Kept =
            [
                nodeJobHarness.IdentityPath,
                Path.Combine(directoryPath, FileName.Settings),
                Path.Combine(directoryPath, FileName.State),
                Path.Combine(directoryPath, FileName.Identity + ".tmp"),
                Path.Combine(directory_Job, "data.bin")
            ];
            foreach (string path in paths_Kept.Skip(1))
            {
                File.WriteAllText(path, "kept");
            }

            List<string> texts = [.. paths_Kept.Select(File.ReadAllText)];

            string directory_Orphan = Path.Combine(directoryPath, DirectoryName.Jobs, Guid.NewGuid().ToString("D"));
            Directory.CreateDirectory(directory_Orphan);
            string path_Claim = Path.Combine(directoryPath, DirectoryName.Claims, Guid.NewGuid().ToString("D") + ".json");
            string[] paths_Deleted =
            [
                Path.Combine(directory_Orphan, "data.bin"),
                path_Claim,
                Path.Combine(directoryPath, FileName.Journal + ".tmp"),
                Path.Combine(directory_Job, "out.partial"),
                Path.Combine(directory_Job, "out.tmp"),
                Path.Combine(directoryPath, DirectoryName.Outbox, "x.json.tmp"),
                Path.Combine(directoryPath, "package.partial")
            ];
            foreach (string path in paths_Deleted)
            {
                File.WriteAllText(path, "gone");
            }

            // The leftovers are still there when the server takes the result and the resume.
            bool? orphanAtResume = null;
            nodeJobHarness.Server.Arriving = x =>
            {
                if (x.Verb == "resume")
                {
                    orphanAtResume = Directory.Exists(directory_Orphan);
                }
            };
            nodeJobHarness.Server.Offer();

            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob.Id) is not null);
            FakeNodeWorker fakeNodeWorker = nodeJobHarness.Host.Worker(fakeNodeJob.Id)!;

            // The start of the resumed job runs beside the look that claims, so the two may arrive in either order.
            List<string> verbs = nodeJobHarness.Server.Verbs();
            Assert.Equal(["complete", "resume", "claim"], verbs.Where(x => x is "complete" or "resume" or "claim").Take(3));
            Assert.False(orphanAtResume);
            NodeJobResumeRequest nodeJobResumeRequest = new(nodeJobHarness.Server.Of("resume")[0].Body);
            Assert.False(nodeJobResumeRequest.WorkerAlive);
            Assert.Equal("{\"tile\":9}", fakeNodeWorker.CheckpointJson);
            Assert.Equal(2, fakeNodeJob.Attempts);
            Assert.Equal(1, fakeNodeJob_Finished.AppliedCount("complete"));
            Assert.Equal(texts, paths_Kept.Select(File.ReadAllText));

            // The journal is written again for the resumed job, through a file of the same name as the leftover.
            await nodeJobHarness.UntilAsync(() => !File.Exists(paths_Deleted[2]), seconds: 3);
            Assert.All(paths_Deleted.Where((x, i) => i != 2), x => Assert.False(File.Exists(x), x));
            Assert.False(Directory.Exists(directory_Orphan));

            await nodeJobHarness.AdvanceAsync(3);
            Assert.Empty(nodeJobHarness.ResumedTexts);
            fakeNodeWorker.Report(9, 20);
            await nodeJobHarness.SettleAsync();
            Assert.Equal("Resumed 'SolveTask' from 45 %", Assert.Single(nodeJobHarness.ResumedTexts));
        }

        /// <summary>
        /// The cleanup removes a link inside a job folder and leaves what it points at.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_CleanupDoesNotFollowLinks()
        {
            await using NodeJobHarness nodeJobHarness = new();
            string directory_Outside = NewNodeDirectory();
            try
            {
                string[] paths = [Path.Combine(directory_Outside, "kept.bin"), Path.Combine(directory_Outside, "kept.tmp"), Path.Combine(directory_Outside, "kept.partial")];
                foreach (string path in paths)
                {
                    File.WriteAllText(path, "kept");
                }

                string directory_Orphan = Path.Combine(nodeJobHarness.DirectoryPath, DirectoryName.Jobs, Guid.NewGuid().ToString("D"));
                Directory.CreateDirectory(directory_Orphan);
                ProcessStartInfo processStartInfo = new("cmd.exe", $"/c mklink /J \"{Path.Combine(directory_Orphan, "link")}\" \"{directory_Outside}\"") { CreateNoWindow = true, RedirectStandardOutput = true };
                using (Process process = Process.Start(processStartInfo)!)
                {
                    await process.WaitForExitAsync();
                    Assert.Equal(0, process.ExitCode);
                }

                await nodeJobHarness.TickAsync();

                Assert.All(paths, x => Assert.True(File.Exists(x), x));
                Assert.False(Directory.Exists(Path.Combine(directory_Orphan, "link")));
                Assert.False(Directory.Exists(directory_Orphan), "The job folder that held a link is still there.");
            }
            finally
            {
                Directory.Delete(directory_Outside, true);
            }
        }

        /// <summary>
        /// A resume the server refuses releases the job and the tray goes on to claim.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_RefusedResumeReleasesTheJob()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness, idempotent: false);
            string directory_Job = new NodeJobStore(nodeJobHarness.DirectoryPath).JobDirectory(fakeNodeJob.Id);
            FakeNodeJob fakeNodeJob_Next = nodeJobHarness.Server.Offer();

            await nodeJobHarness.RunJobsAsync(fakeNodeJob_Next);

            Assert.Equal(NodeJobStatus.Expired, fakeNodeJob.Status);
            Assert.Equal(fakeNodeJob_Next.Id, Assert.Single(nodeJobHarness.Manager.HeldJobs()).JobId);
            Assert.False(Directory.Exists(directory_Job));
            Assert.Null(nodeJobHarness.Host.Worker(fakeNodeJob.Id));
        }

        /// <summary>
        /// The answer of a restart-resume is lost: the repeat gets the same new claim, one attempt is counted and one worker starts.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_LostResumeAnswerCountsOneAttempt()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            nodeJobHarness.Server.Fault("resume", FakeNodeFault.Lose);

            await nodeJobHarness.TickAsync();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob.Id) is not null && fakeNodeJob.Status == NodeJobStatus.Running);

            Assert.Equal(2, nodeJobHarness.Server.Of("resume").Count);
            Assert.Equal(1, fakeNodeJob.AppliedCount("resume"));
            Assert.Equal(2, fakeNodeJob.Attempts);
            Assert.Equal(fakeNodeJob.ClaimId, Assert.Single(nodeJobHarness.Manager.HeldJobs()).ClaimId);
            Assert.Single(nodeJobHarness.Host.Workers);
        }

        /// <summary>
        /// The journal cannot be written when a resume answers: the resume is tried again and the server counts one attempt for the restart.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_UnwrittenJournalAtResumeCountsOneAttempt()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            await nodeJobHarness.SettleAsync();
            Directory.CreateDirectory(nodeJobHarness.JournalPath + ".tmp");

            // The first look deletes leftover files; the folder stays in the way of the write.
            await nodeJobHarness.TickAsync();
            Assert.Single(nodeJobHarness.Server.Of("resume"));
            Assert.Empty(nodeJobHarness.Host.Workers);

            Directory.Delete(nodeJobHarness.JournalPath + ".tmp");
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob.Id) is not null, seconds: 30);

            Assert.Equal(2, fakeNodeJob.Attempts);
        }

        /// <summary>
        /// A job whose stored claim cannot be read is given back and forgotten.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_DamagedClaimIsGivenBack()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            File.WriteAllText(Path.Combine(nodeJobHarness.DirectoryPath, DirectoryName.Claims, fakeNodeJob.Id.ToString("D") + ".json"), "{ \"JobId\": ");

            await nodeJobHarness.TickAsync();

            Assert.Equal(1, fakeNodeJob.AppliedCount("abandon"));
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
            Assert.Empty(nodeJobHarness.Host.Workers);
        }

        /// <summary>
        /// A finished result that cannot be delivered yet is neither resumed nor computed again when the server hands the job out once more.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_UndeliveredResultIsNotComputedAgain()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            Assert.True(new NodeOutboxStore(nodeJobHarness.DirectoryPath).Write(Completion(fakeNodeJob, nodeJobHarness)));
            nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 100, 503);

            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(5);
            Assert.Empty(nodeJobHarness.Server.Of("resume"));

            // The same job comes back from a claim.
            nodeJobHarness.Server.Offer(x => x.Id = fakeNodeJob.Id);
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(5);

            Assert.Single(nodeJobHarness.Server.Of("claim"));
            Assert.Empty(nodeJobHarness.Host.Workers);
            Assert.True(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
        }

        /// <summary>
        /// A resume that finds the server unavailable is repeated with growing pauses, and nothing is claimed while it waits.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_ResumeIsRepeatedBeforeAnyClaim()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            nodeJobHarness.Server.Offer();
            nodeJobHarness.Server.Fault("resume", FakeNodeFault.Refuse, 4, 503);

            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(2);
            Assert.Empty(nodeJobHarness.Server.Of("claim"));
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob.Id) is not null, seconds: 30);

            Assert.Equal(5, nodeJobHarness.Server.Of("resume").Count);
            List<double> pauses = [.. nodeJobHarness.Server.Of("resume").Zip(nodeJobHarness.Server.Of("resume").Skip(1), (x, y) => (y.At - x.At).TotalSeconds)];
            Assert.Equal(pauses.Order(), pauses);
            Assert.True(pauses[^1] >= 8);
            Assert.Equal("resume", nodeJobHarness.Server.Verbs()[0]);
        }

        /// <summary>
        /// Ending the loop of the jobs kills the workers and keeps the journal for the next start, which resumes the job.
        /// </summary>
        [MediumFact]
        public async Task NodeJobRecovery_EndedLoopKeepsTheJournal()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            using System.Threading.CancellationTokenSource cancellationTokenSource = new();
            nodeJobHarness.Offer();
            Task task = Task.Run(() => nodeJobHarness.Manager.RunAsync(cancellationTokenSource.Token));
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Running && nodeJobHarness.Host.Workers.Count == 1, tick: false);
            FakeNodeWorker fakeNodeWorker = nodeJobHarness.Host.Workers[0];

            await cancellationTokenSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            await nodeJobHarness.UntilAsync(() => !nodeJobHarness.Manager.IsRunning, tick: false);

            Assert.True(fakeNodeWorker.IsKilled);
            Assert.Single(nodeJobHarness.Manager.HeldJobs());
            Assert.False(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));

            nodeJobHarness.Restart();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Workers.Count == 2);
            Assert.Equal(2, fakeNodeJob.Attempts);
        }
    }
}