using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A success answer that is not the state of this job, such as the page of a captive portal, does not remove the end from the outbox.
        /// </summary>
        [Fact]
        public async Task NodeOutboxSender_AnswerWithoutTheJobIsNotDelivery()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (NodeOutboxStore nodeOutboxStore, NodeOutboxSender nodeOutboxSender, NodeSession nodeSession) = OutboxOf(nodeJobHarness);
            using (nodeSession)
            using (nodeOutboxSender)
            {
                FakeNodeJob fakeNodeJob = ClaimedJob(nodeJobHarness);
                Assert.True(nodeOutboxStore.Write(Completion(fakeNodeJob, nodeJobHarness)));

                (int Status, string Text)[] answers =
                [
                    (200, "<html><body>Sign in to the network</body></html>"),
                    (200, "{}"),
                    (200, "[]"),
                    (200, ""),
                    (204, ""),
                    (200, new NodeJobStateResult(Guid.NewGuid(), NodeJobStatus.Succeeded, NodeJobReason.Undefined).ToJsonObject()!.ToJsonString())
                ];

                foreach ((int status, string text) in answers)
                {
                    nodeJobHarness.Server.Override = x => x.Verb == "complete" ? new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "text/html") } : null;

                    Assert.Empty(await nodeOutboxSender.DeliverAsync(true));
                    Assert.True(nodeOutboxStore.Contains(fakeNodeJob.Id), status + " " + text);
                    Assert.False(File.Exists(nodeJobHarness.RejectedPath(fakeNodeJob.Id)), status + " " + text);
                }

                nodeJobHarness.Server.Override = null;
                Assert.Single(await nodeOutboxSender.DeliverAsync(true));
                Assert.False(nodeOutboxStore.Contains(fakeNodeJob.Id));
                Assert.Equal(NodeJobStatus.Succeeded, fakeNodeJob.Status);
            }
        }

        /// <summary>
        /// A journal that cannot be read for the moment is neither taken as empty for good nor overwritten: nothing is written or deleted until it can be read.
        /// </summary>
        [Fact]
        public void NodeJobStore_UnreadableJournalIsLeftAlone()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                NodeJournalEntry nodeJournalEntry = new(Guid.NewGuid(), Guid.NewGuid(), "aa", "folder", DateTimeOffset.UtcNow, 120, 86400);
                Assert.True(new NodeJobStore(directoryPath).Write(nodeJournalEntry));
                string path = Path.Combine(directoryPath, FileName.Journal);
                string text = File.ReadAllText(path);

                NodeJobStore nodeJobStore = new(directoryPath);
                using (FileStream fileStream = new(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.Empty(nodeJobStore.Entries());
                    Assert.Null(nodeJobStore.Entry(nodeJournalEntry.JobId));
                    Assert.False(nodeJobStore.Write(new NodeJournalEntry(Guid.NewGuid(), Guid.NewGuid(), "bb", "folder", DateTimeOffset.UtcNow, 120, 86400)));
                    nodeJobStore.Release(nodeJournalEntry.JobId);
                    nodeJobStore.Clean();
                }

                Assert.Equal(text, File.ReadAllText(path));
                Assert.True(Directory.Exists(nodeJobStore.JobDirectory(nodeJournalEntry.JobId)));
                Assert.Equal(nodeJournalEntry.JobId, Assert.Single(nodeJobStore.Entries()).JobId);
                Assert.True(nodeJobStore.Write(new NodeJournalEntry(Guid.NewGuid(), Guid.NewGuid(), "bb", "folder", DateTimeOffset.UtcNow, 120, 86400)));
                Assert.Equal(2, new NodeJobStore(directoryPath).Entries().Count);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// A tray that starts while the journal is held by another program resumes the job once the journal can be read.
        /// </summary>
        [MediumFact]
        public async Task NodeJobStore_JournalHeldAtTheStartIsResumedLater()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);

            using (FileStream fileStream = new(nodeJobHarness.JournalPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await nodeJobHarness.TickAsync();
                await nodeJobHarness.AdvanceAsync(3);
                Assert.Empty(nodeJobHarness.Server.Requests);
            }

            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob.Id) is not null, seconds: 10);
        }

        /// <summary>
        /// While the node key cannot be opened the session is refused and the jobs stay: journal and outbox keep them for the day the key opens again.
        /// </summary>
        [MediumFact]
        public async Task NodeJobManager_UnopenableKeyKeepsTheJobs()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            nodeJobHarness.KeyStore.Unopenable.Add("stub.key");

            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(10);

            Assert.Equal(fakeNodeJob.Id, Assert.Single(nodeJobHarness.Manager.HeldJobs()).JobId);
            Assert.Empty(nodeJobHarness.Server.Requests);

            nodeJobHarness.KeyStore.Unopenable.Clear();
            nodeJobHarness.Restart();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob.Id) is not null, seconds: 10);
        }
    }
}