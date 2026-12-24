using DiGi.Node.Enums;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a filter by a job status reads every stored status that can show as it: a lapsed claim as Interrupted and a cancel request as Queued or Canceled, any other status as itself, and no status as any.
        /// </summary>
        [Fact]
        public void NodeJobStoredStatuses()
        {
            Assert.Null(DiGi.Node.PostgreSQL.Query.NodeJobStoredStatuses(null));
            Assert.Equal([(short)NodeJobStatus.Interrupted, (short)NodeJobStatus.Claimed, (short)NodeJobStatus.Running], DiGi.Node.PostgreSQL.Query.NodeJobStoredStatuses(NodeJobStatus.Interrupted)!);
            Assert.Equal([(short)NodeJobStatus.Queued, (short)NodeJobStatus.CancelRequested], DiGi.Node.PostgreSQL.Query.NodeJobStoredStatuses(NodeJobStatus.Queued)!);
            Assert.Equal([(short)NodeJobStatus.Canceled, (short)NodeJobStatus.CancelRequested], DiGi.Node.PostgreSQL.Query.NodeJobStoredStatuses(NodeJobStatus.Canceled)!);
            Assert.Equal([(short)NodeJobStatus.Failed], DiGi.Node.PostgreSQL.Query.NodeJobStoredStatuses(NodeJobStatus.Failed)!);
        }
    }
}
