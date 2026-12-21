using DiGi.Node.Enums;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the ranking of 10 §4.1: each machine loses to the one before it on one criterion and beats it on every later one.
        /// </summary>
        [Fact]
        public void NodeRankKey_Order()
        {
            (string Name, (int, int, int, int, int, int, long) Key)[] machines =
            [
                ("default", Query.NodeRankKey(NodeFit.BelowRecommended, NodeStatus.Available, true, false, 9, null)),
                ("fastest", Query.NodeRankKey(NodeFit.Fits, NodeStatus.Available, false, true, 0, 31200)),
                ("slower", Query.NodeRankKey(NodeFit.Fits, NodeStatus.Available, false, true, 0, 9100)),
                ("noScore", Query.NodeRankKey(NodeFit.Fits, NodeStatus.Available, false, true, 0, null)),
                ("queued", Query.NodeRankKey(NodeFit.Fits, NodeStatus.Available, false, true, 1, 40000)),
                ("shared", Query.NodeRankKey(NodeFit.Fits, NodeStatus.Available, false, false, 0, 40000)),
                ("busy", Query.NodeRankKey(NodeFit.Fits, NodeStatus.Busy, false, true, 0, 40000)),
                ("unavailable", Query.NodeRankKey(NodeFit.Fits, NodeStatus.Unavailable, false, true, 0, 40000)),
                ("belowRecommended", Query.NodeRankKey(NodeFit.BelowRecommended, NodeStatus.Available, false, true, 0, 40000)),
                ("doesNotFit", Query.NodeRankKey(NodeFit.DoesNotFit, NodeStatus.Available, true, true, 0, 50000)),
            ];

            string[] expected = [.. machines.Select(x => x.Name)];

            Assert.Equal(expected, machines.Reverse().OrderBy(x => x.Key).Select(x => x.Name));
            Assert.Equal(machines.Length, machines.Select(x => x.Key).Distinct().Count());
        }

        /// <summary>
        /// Verifies that the default machine comes first only while it is available and meets the minimum (D58), that a machine that does not fit has no rank and which statuses count as busy.
        /// </summary>
        [Fact]
        public void NodeRankKey_DefaultAndNoRank()
        {
            Assert.Equal(0, Query.NodeRankKey(NodeFit.Fits, NodeStatus.Available, true, true, 0, 1).Default);
            Assert.Equal(1, Query.NodeRankKey(NodeFit.Fits, NodeStatus.Busy, true, true, 0, 1).Default);
            Assert.Equal(1, Query.NodeRankKey(NodeFit.Fits, NodeStatus.Unavailable, true, true, 0, 1).Default);
            Assert.Equal(1, Query.NodeRankKey(NodeFit.DoesNotFit, NodeStatus.Available, true, true, 0, 1).Default);

            Assert.Equal(1, Query.NodeRankKey(NodeFit.DoesNotFit, NodeStatus.Available, false, true, 0, 1).NoRank);
            Assert.Equal(1, Query.NodeRankKey(NodeFit.Undefined, NodeStatus.Available, false, true, 0, 1).NoRank);
            Assert.Equal(0, Query.NodeRankKey(NodeFit.BelowRecommended, NodeStatus.Unavailable, false, true, 0, 1).NoRank);

            Assert.Equal(1, Query.NodeRankKey(NodeFit.Fits, NodeStatus.BusyConnectionDelayed, false, true, 0, 1).Availability);
            Assert.Equal(2, Query.NodeRankKey(NodeFit.Fits, NodeStatus.Paused, false, true, 0, 1).Availability);
        }
    }
}
