using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Text.Json.Nodes;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The journal entry, the outbox entry and what a worker says survive a JSON round trip and are copied whole.
        /// </summary>
        [Fact]
        public void NodeJobData_SerializationCheck()
        {
            NodeJobMeasures nodeJobMeasures = new(256, 1.5, null, 12, 3, 4, 8, 2048);

            NodeJournalEntry nodeJournalEntry = new(Guid.NewGuid(), Guid.NewGuid(), "aa", "folder", new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero), 120, 86400);
            DiGi.Core.xUnit.Query.SerializationCheck(nodeJournalEntry);
            NodeJournalEntry nodeJournalEntry_Copy = new(nodeJournalEntry);
            Assert.Equal(nodeJournalEntry.ToJsonObject()!.ToJsonString(), nodeJournalEntry_Copy.ToJsonObject()!.ToJsonString());
            Assert.Equal(nodeJournalEntry.ClaimId, nodeJournalEntry_Copy.ClaimId);
            Assert.Equal(86400, nodeJournalEntry_Copy.ResumeLimitSeconds);

            NodeOutboxEntry nodeOutboxEntry = new(Guid.NewGuid(), Guid.NewGuid(), NodeOutboxKind.Complete, NodeJobReason.Undefined, "{\"n\":1}", "type", "message", nodeJobMeasures, new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero), [CollectOutput()]);
            DiGi.Core.xUnit.Query.SerializationCheck(nodeOutboxEntry);
            NodeOutboxEntry nodeOutboxEntry_Copy = new(nodeOutboxEntry);
            Assert.Equal(nodeOutboxEntry.ToJsonObject()!.ToJsonString(), nodeOutboxEntry_Copy.ToJsonObject()!.ToJsonString());
            Assert.Equal(NodeOutboxKind.Complete, nodeOutboxEntry_Copy.Kind);
            Assert.Equal("{\"n\":1}", nodeOutboxEntry_Copy.ResultJson);
            Assert.NotNull(nodeOutboxEntry_Copy.Measures);
            Assert.Equal("a.csv", Assert.Single(nodeOutboxEntry_Copy.Outputs!).FileName);

            // An entry an older tray wrote.
            JsonObject jsonObject = nodeOutboxEntry.ToJsonObject()!;
            Assert.True(jsonObject.Remove("Outputs"));
            Assert.Equal((nodeOutboxEntry.JobId, null), (new NodeOutboxEntry(jsonObject).JobId, new NodeOutboxEntry(jsonObject).Outputs));

            NodeOutboxOutput nodeOutboxOutput = CollectOutput();
            DiGi.Core.xUnit.Query.SerializationCheck(nodeOutboxOutput);
            NodeOutboxOutput nodeOutboxOutput_Copy = new(nodeOutboxOutput);
            Assert.Equal(("tables", NodeArtifactKind.File, "abc", "text/csv", "a.csv", 2), (nodeOutboxOutput_Copy.Name, nodeOutboxOutput_Copy.Kind, nodeOutboxOutput_Copy.Sha256, nodeOutboxOutput_Copy.MediaType, nodeOutboxOutput_Copy.FileName, nodeOutboxOutput_Copy.PartCount));

            NodeOutboxTransfer nodeOutboxTransfer = new(Guid.NewGuid(), 3, true);
            DiGi.Core.xUnit.Query.SerializationCheck(nodeOutboxTransfer);
            NodeOutboxTransfer nodeOutboxTransfer_Copy = new(nodeOutboxTransfer);
            Assert.Equal((nodeOutboxTransfer.UploadId, 3, true), (nodeOutboxTransfer_Copy.UploadId, nodeOutboxTransfer_Copy.PartCount, nodeOutboxTransfer_Copy.IsCommitted));

            NodeOutboxUpload nodeOutboxUpload = new([nodeOutboxTransfer], new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
            DiGi.Core.xUnit.Query.SerializationCheck(nodeOutboxUpload);
            NodeOutboxUpload nodeOutboxUpload_Copy = new(nodeOutboxUpload);
            Assert.Equal((nodeOutboxTransfer.UploadId, nodeOutboxUpload.CommittedAt), (Assert.Single(nodeOutboxUpload_Copy.NodeOutboxTransfers!).UploadId, nodeOutboxUpload_Copy.CommittedAt));

            NodeWorkerOutcome nodeWorkerOutcome = new(NodeOutboxKind.Fail, NodeJobReason.Crash, null, "type", "message", nodeJobMeasures, [CollectOutput()]);
            DiGi.Core.xUnit.Query.SerializationCheck(nodeWorkerOutcome);
            NodeWorkerOutcome nodeWorkerOutcome_Copy = new(nodeWorkerOutcome);
            Assert.Equal(nodeWorkerOutcome.ToJsonObject()!.ToJsonString(), nodeWorkerOutcome_Copy.ToJsonObject()!.ToJsonString());
            Assert.Equal(NodeJobReason.Crash, nodeWorkerOutcome_Copy.Reason);
            Assert.Equal(2, Assert.Single(nodeWorkerOutcome_Copy.Outputs!).PartCount);

            NodeWorkerReport nodeWorkerReport = new(1, 4, "message", ["line"], "{\"tile\":1}");
            DiGi.Core.xUnit.Query.SerializationCheck(nodeWorkerReport);
            NodeWorkerReport nodeWorkerReport_Copy = new(nodeWorkerReport);
            Assert.Equal(nodeWorkerReport.ToJsonObject()!.ToJsonString(), nodeWorkerReport_Copy.ToJsonObject()!.ToJsonString());
            Assert.Equal(["line"], nodeWorkerReport_Copy.LogLines);
        }

        /// <summary>
        /// What a worker ends with that the server would refuse forever becomes a failure the server takes.
        /// </summary>
        [Fact]
        public void NodeJobData_OutcomeTheServerWouldRefuse()
        {
            Guid jobId = Guid.NewGuid();
            Guid claimId = Guid.NewGuid();
            DateTimeOffset now = DateTimeOffset.UtcNow;

            (NodeWorkerOutcome? Outcome, NodeJobReason Reason, string ErrorType)[] cases =
            [
                (null, NodeJobReason.Crash, "NoOutcome"),
                (new NodeWorkerOutcome(NodeOutboxKind.Undefined, NodeJobReason.Undefined, null, null, null, null), NodeJobReason.Crash, "NoOutcome"),
                (new NodeWorkerOutcome(NodeOutboxKind.Complete, NodeJobReason.Undefined, null, null, null, null), NodeJobReason.Crash, "NoResult"),
                (new NodeWorkerOutcome(NodeOutboxKind.Complete, NodeJobReason.Undefined, "\"" + new string('a', 1024 * 1024) + "\"", null, null, null, [CollectOutput()]), NodeJobReason.OutputLimitExceeded, "ResultTooLarge")
            ];

            foreach ((NodeWorkerOutcome? outcome, NodeJobReason reason, string errorType) in cases)
            {
                NodeOutboxEntry nodeOutboxEntry = DiGi.Node.UI.Create.NodeOutboxEntry(jobId, claimId, outcome, now);

                Assert.Equal(NodeOutboxKind.Fail, nodeOutboxEntry.Kind);
                Assert.Equal(reason, nodeOutboxEntry.Reason);
                Assert.Equal(errorType, nodeOutboxEntry.ErrorType);
                Assert.Null(nodeOutboxEntry.ResultJson);
                Assert.Null(nodeOutboxEntry.Outputs);
            }

            NodeOutboxEntry nodeOutboxEntry_Complete = DiGi.Node.UI.Create.NodeOutboxEntry(jobId, claimId, new NodeWorkerOutcome(NodeOutboxKind.Complete, NodeJobReason.Undefined, "{}", null, null, null, [CollectOutput()]), now);
            Assert.Equal(NodeOutboxKind.Complete, nodeOutboxEntry_Complete.Kind);
            Assert.Equal("{}", nodeOutboxEntry_Complete.ResultJson);
            Assert.Single(nodeOutboxEntry_Complete.Outputs!);
        }
    }
}