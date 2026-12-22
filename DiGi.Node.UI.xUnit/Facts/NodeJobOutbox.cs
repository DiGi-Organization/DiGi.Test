using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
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
        /// The outbox keeps a transition through a refused request, a lost network and an unanswered server, waits between the tries, and removes it only after 200.
        /// </summary>
        [Fact]
        public async Task NodeOutboxSender_RetriesUntilTheServerTakesIt()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (NodeOutboxStore nodeOutboxStore, NodeOutboxSender nodeOutboxSender, NodeSession nodeSession) = OutboxOf(nodeJobHarness);
            using (nodeSession)
            using (nodeOutboxSender)
            {
                FakeNodeJob fakeNodeJob = ClaimedJob(nodeJobHarness);
                Assert.True(nodeOutboxStore.Write(Completion(fakeNodeJob, nodeJobHarness)));
                nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 1, 503);
                nodeJobHarness.Server.Fault("complete", FakeNodeFault.Drop);
                nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 1, 500);
                nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 1, 401);
                nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 1, 401);
                nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 1, 429);

                int tries = 0;
                while (nodeOutboxStore.Contains(fakeNodeJob.Id) && tries < 20)
                {
                    await nodeOutboxSender.DeliverAsync();
                    nodeJobHarness.Clock.Advance(Timing.LongestOutboxRetry);
                    tries++;
                }

                // Two 401 answers are one try: the session is opened again in between.
                Assert.Equal(6, tries);
                Assert.Equal(7, nodeJobHarness.Server.Of("complete").Count);
                Assert.Equal(1, fakeNodeJob.AppliedCount("complete"));
                Assert.False(File.Exists(nodeJobHarness.RejectedPath(fakeNodeJob.Id)));
            }
        }

        /// <summary>
        /// A transition the server refuses for good (404, 409, 400, 413) is moved to the rejected folder and not sent again.
        /// </summary>
        [Fact]
        public async Task NodeOutboxSender_DefinitiveRefusalIsSetAside()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (NodeOutboxStore nodeOutboxStore, NodeOutboxSender nodeOutboxSender, NodeSession nodeSession) = OutboxOf(nodeJobHarness);
            using (nodeSession)
            using (nodeOutboxSender)
            {
                foreach (int status in new[] { 404, 409, 400, 413 })
                {
                    FakeNodeJob fakeNodeJob = ClaimedJob(nodeJobHarness);
                    Assert.True(nodeOutboxStore.Write(Completion(fakeNodeJob, nodeJobHarness)));
                    nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 1, status);

                    NodeOutboxEntry nodeOutboxEntry = Assert.Single(await nodeOutboxSender.DeliverAsync());

                    Assert.Equal(fakeNodeJob.Id, nodeOutboxEntry.JobId);
                    Assert.False(nodeOutboxStore.Contains(fakeNodeJob.Id));
                    Assert.True(File.Exists(nodeJobHarness.RejectedPath(fakeNodeJob.Id)));
                }

                await nodeOutboxSender.DeliverAsync(true);
                Assert.Equal(4, nodeJobHarness.Server.Of("complete").Count);
            }
        }

        /// <summary>
        /// The server's Retry-After is waited for, and each kind of transition goes to its own route.
        /// </summary>
        [Fact]
        public async Task NodeOutboxSender_RetryAfterAndRoutes()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (NodeOutboxStore nodeOutboxStore, NodeOutboxSender nodeOutboxSender, NodeSession nodeSession) = OutboxOf(nodeJobHarness);
            using (nodeSession)
            using (nodeOutboxSender)
            {
                FakeNodeJob fakeNodeJob = ClaimedJob(nodeJobHarness);
                Assert.True(nodeOutboxStore.Write(Completion(fakeNodeJob, nodeJobHarness)));
                nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 1, 503, TimeSpan.FromSeconds(300));

                await nodeOutboxSender.DeliverAsync();
                nodeJobHarness.Clock.Advance(TimeSpan.FromSeconds(299));
                await nodeOutboxSender.DeliverAsync();
                Assert.Single(nodeJobHarness.Server.Of("complete"));

                nodeJobHarness.Clock.Advance(TimeSpan.FromSeconds(1));
                await nodeOutboxSender.DeliverAsync();
                Assert.Equal(2, nodeJobHarness.Server.Of("complete").Count);

                foreach ((NodeOutboxKind nodeOutboxKind, string verb) in new[] { (NodeOutboxKind.Fail, "fail"), (NodeOutboxKind.Canceled, "canceled"), (NodeOutboxKind.Abandon, "abandon") })
                {
                    FakeNodeJob fakeNodeJob_Kind = ClaimedJob(nodeJobHarness);
                    Assert.True(nodeOutboxStore.Write(new NodeOutboxEntry(fakeNodeJob_Kind.Id, fakeNodeJob_Kind.ClaimId, nodeOutboxKind, NodeJobReason.AtMachine, null, "Type", "Message", null, nodeJobHarness.Clock.GetUtcNow())));
                    await nodeOutboxSender.DeliverAsync();
                    Assert.Equal(1, fakeNodeJob_Kind.AppliedCount(verb));
                }

                Assert.Empty(nodeOutboxStore.Entries());
            }
        }

        /// <summary>
        /// A refused transition is kept for 7 days from the refusal and then deleted.
        /// </summary>
        [Fact]
        public void NodeOutboxStore_RejectedIsKeptSevenDays()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                NodeJobClock nodeJobClock = new();
                NodeOutboxStore nodeOutboxStore = new(directoryPath, nodeJobClock);
                Guid jobId = Guid.NewGuid();
                Assert.True(nodeOutboxStore.Write(new NodeOutboxEntry(jobId, Guid.NewGuid(), NodeOutboxKind.Fail, NodeJobReason.Crash, null, null, null, null, nodeJobClock.GetUtcNow())));
                nodeOutboxStore.Reject(jobId);
                string path = Path.Combine(directoryPath, DirectoryName.Outbox, DirectoryName.Rejected, jobId.ToString("D") + ".json");

                nodeJobClock.Advance(Timing.RejectedOutbox - TimeSpan.FromMinutes(1));
                nodeOutboxStore.Sweep();
                Assert.True(File.Exists(path));

                nodeJobClock.Advance(TimeSpan.FromMinutes(2));
                nodeOutboxStore.Sweep();
                Assert.False(File.Exists(path));
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// A journal and an outbox entry are written whole or not at all: while the write cannot happen the old file stays as it was, and no half file appears.
        /// </summary>
        [Fact]
        public void NodeJobStore_AndOutbox_KeepTheOldFileWhenAWriteFails()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                NodeJobStore nodeJobStore = new(directoryPath);
                NodeOutboxStore nodeOutboxStore = new(directoryPath);
                NodeJournalEntry nodeJournalEntry = new(Guid.NewGuid(), Guid.NewGuid(), "aa", "folder", DateTimeOffset.UtcNow, 120, 86400);
                NodeOutboxEntry nodeOutboxEntry = new(Guid.NewGuid(), Guid.NewGuid(), NodeOutboxKind.Complete, NodeJobReason.Undefined, "{\"n\":1}", null, null, null, DateTimeOffset.UtcNow);
                Assert.True(nodeJobStore.Write(nodeJournalEntry));
                Assert.True(nodeOutboxStore.Write(nodeOutboxEntry));

                string path_Journal = Path.Combine(directoryPath, FileName.Journal);
                string path_Entry = Path.Combine(directoryPath, DirectoryName.Outbox, nodeOutboxEntry.JobId.ToString("D") + ".json");
                string text_Journal = File.ReadAllText(path_Journal);
                string text_Entry = File.ReadAllText(path_Entry);

                // A folder in the way of the temporary file stands for a disk that cannot be written.
                Directory.CreateDirectory(path_Journal + ".tmp");
                Directory.CreateDirectory(path_Entry + ".tmp");

                Assert.False(nodeJobStore.Write(new NodeJournalEntry(Guid.NewGuid(), Guid.NewGuid(), "bb", "folder", DateTimeOffset.UtcNow, 120, 86400)));
                Assert.False(nodeOutboxStore.Write(new NodeOutboxEntry(nodeOutboxEntry.JobId, nodeOutboxEntry.ClaimId, NodeOutboxKind.Fail, NodeJobReason.Crash, null, null, null, null, DateTimeOffset.UtcNow)));

                Assert.Equal(text_Journal, File.ReadAllText(path_Journal));
                Assert.Equal(text_Entry, File.ReadAllText(path_Entry));
                Assert.Equal(nodeJournalEntry.JobId, Assert.Single(new NodeJobStore(directoryPath).Entries()).JobId);
                Assert.Equal("{\"n\":1}", Assert.Single(nodeOutboxStore.Entries()).ResultJson);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// A damaged journal of any kind does not stop the tray: it looks, claims and runs, and no job folder is deleted on the word of a file that cannot be read.
        /// </summary>
        [MediumFact]
        public async Task NodeJobStore_DamagedJournalDoesNotStopTheTray()
        {
            string[] texts = ["", "[{\"JobId\":", new string('\0', 64), "{}", "null", "[1,\"a\",null,{}]", "[{\"JobId\":5,\"ClaimId\":\"x\"}]"];
            foreach (string text in texts)
            {
                await using NodeJobHarness nodeJobHarness = new();
                File.WriteAllText(nodeJobHarness.JournalPath, text);
                string directory_Kept = Path.Combine(nodeJobHarness.DirectoryPath, DirectoryName.Jobs, Guid.NewGuid().ToString("D"));
                Directory.CreateDirectory(directory_Kept);
                bool isEmptyList = text.StartsWith("[1", StringComparison.Ordinal);

                (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
                fakeNodeWorker.Complete();
                await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded);

                // A list that reads as empty is a readable journal, so its orphans go.
                if (!isEmptyList)
                {
                    Assert.True(Directory.Exists(directory_Kept), text);
                }
            }
        }

        /// <summary>
        /// A damaged outbox file is set aside and the others are delivered.
        /// </summary>
        [MediumFact]
        public async Task NodeOutboxStore_DamagedFileIsSetAside()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = ClaimedJob(nodeJobHarness);
            NodeOutboxStore nodeOutboxStore = new(nodeJobHarness.DirectoryPath, nodeJobHarness.Clock);
            Assert.True(nodeOutboxStore.Write(Completion(fakeNodeJob, nodeJobHarness)));

            string[] texts = ["", "{", "[]", "{\"JobId\":7}", new string('\0', 64), "{\"_type\":\"x\"}"];
            List<Guid> jobIds = [];
            foreach (string text in texts)
            {
                jobIds.Add(Guid.NewGuid());
                File.WriteAllText(nodeJobHarness.OutboxPath(jobIds[^1]), text);
            }

            await nodeJobHarness.TickAsync();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded, seconds: 10);

            Assert.All(jobIds, x => Assert.False(File.Exists(nodeJobHarness.OutboxPath(x))));
            Assert.All(jobIds, x => Assert.True(File.Exists(nodeJobHarness.RejectedPath(x))));
            Assert.Single(nodeJobHarness.Server.Of("complete"));
        }

        /// <summary>
        /// A job whose journal cannot be written is given back to the queue and is not held by this machine afterwards.
        /// </summary>
        [MediumFact]
        public async Task NodeJobStore_JobWithoutJournalIsNotHeld()
        {
            await using NodeJobHarness nodeJobHarness = new();
            await nodeJobHarness.TickAsync();
            Directory.CreateDirectory(nodeJobHarness.JournalPath + ".tmp");

            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer(x => x.Idempotent = false);
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();

            Assert.Equal(1, fakeNodeJob.AppliedCount("abandon"));
            Assert.False(File.Exists(nodeJobHarness.JournalPath));

            int count = nodeJobHarness.Server.Requests.Count;
            List<NodeHeldJob> nodeHeldJobs = nodeJobHarness.Manager.HeldJobs();
            await nodeJobHarness.AdvanceAsync(3);

            Assert.Empty(nodeHeldJobs);
            Assert.Equal(count, nodeJobHarness.Server.Requests.Count);
            Assert.Empty(nodeJobHarness.Host.Workers);
        }

        /// <summary>
        /// An end of a job that cannot be written to the outbox is written again until it works, and is then delivered; nothing is posted before it is on disk.
        /// </summary>
        [MediumFact]
        public async Task NodeJobStore_ResultIsNotPostedBeforeItIsOnDisk()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            Directory.CreateDirectory(nodeJobHarness.OutboxPath(fakeNodeJob.Id) + ".tmp");

            fakeNodeWorker.Complete();
            await nodeJobHarness.AdvanceAsync(5);
            Assert.Empty(nodeJobHarness.Server.Of("complete"));
            Assert.Single(nodeJobHarness.Manager.HeldJobs());

            Directory.Delete(nodeJobHarness.OutboxPath(fakeNodeJob.Id) + ".tmp");
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded, seconds: 20);
            Assert.Equal(1, fakeNodeJob.AppliedCount("complete"));
        }

        private static FakeNodeJob ClaimedJob(NodeJobHarness nodeJobHarness)
        {
            FakeNodeJob result = nodeJobHarness.Server.Offer();
            result.Status = NodeJobStatus.Running;
            result.ClaimId = Guid.NewGuid();
            result.LeaseExpiresAt = DateTimeOffset.MaxValue;

            return result;
        }

        private static NodeOutboxEntry Completion(FakeNodeJob fakeNodeJob, NodeJobHarness nodeJobHarness)
        {
            return new NodeOutboxEntry(fakeNodeJob.Id, fakeNodeJob.ClaimId, NodeOutboxKind.Complete, NodeJobReason.Undefined, "{\"done\":1}", null, null, null, nodeJobHarness.Clock.GetUtcNow());
        }

        private static (NodeOutboxStore NodeOutboxStore, NodeOutboxSender NodeOutboxSender, NodeSession NodeSession) OutboxOf(NodeJobHarness nodeJobHarness)
        {
            MemoryNodeKeyStore memoryNodeKeyStore = new();
            memoryNodeKeyStore.Create("stub.key");
            NodeWebAPIClient nodeWebAPIClient = ClientOf(nodeJobHarness.Server);
            NodeSession nodeSession = new(memoryNodeKeyStore, nodeWebAPIClient, nodeJobHarness.IdentityPath, nodeJobHarness.Clock);
            NodeOutboxStore nodeOutboxStore = new(nodeJobHarness.DirectoryPath, nodeJobHarness.Clock);

            return (nodeOutboxStore, new NodeOutboxSender(nodeOutboxStore, new NodeJobChannel(nodeSession, nodeWebAPIClient), nodeJobHarness.Clock), nodeSession);
        }
    }
}