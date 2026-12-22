using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Text.Json.Nodes;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        private static readonly DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        private static readonly Guid nodeId = new("5b0c0000-0000-0000-0000-000000000001");

        /// <summary>
        /// Verifies every row of the status table. Each machine also matches a later row, so the case proves the order and not only the rule.
        /// </summary>
        /// <param name="expected">The expected status.</param>
        /// <param name="silentSeconds">The time since the machine was last heard from, or null when it never was.</param>
        /// <param name="change">What differs from a healthy idle machine, separated by spaces.</param>
        [Theory]
        [InlineData(NodeStatus.Removed, null, "revoked")]
        [InlineData(NodeStatus.Pending, null, "oldVersion")]
        [InlineData(NodeStatus.UpdateRequired, 0, "oldVersion oldWindows")]
        [InlineData(NodeStatus.UpdateRequired, 0, "badVersion oldWindows")]
        [InlineData(NodeStatus.WindowsTooOld, 0, "oldWindows sandboxFailed")]
        [InlineData(NodeStatus.WindowsTooOld, 0, "unknownWindows sandboxFailed")]
        [InlineData(NodeStatus.SandboxCheckFailed, 200, "sandboxFailed serverStarted")]
        [InlineData(NodeStatus.SandboxCheckFailed, 0, "sandboxUnknown")]
        [InlineData(NodeStatus.CheckingConnection, 200, "serverStarted")]
        [InlineData(NodeStatus.UnavailableJobWaiting, 200, "interruptedJob paused")]
        [InlineData(NodeStatus.UnavailableJobWaiting, 200, "expiredJob paused")]
        [InlineData(NodeStatus.Unavailable, 200, "paused")]
        [InlineData(NodeStatus.Paused, 40, "paused liveJob")]
        [InlineData(NodeStatus.BusyConnectionDelayed, 31, "liveJob")]
        [InlineData(NodeStatus.Busy, 30, "busy liveJob")]
        [InlineData(NodeStatus.Busy, 40, "busy")]
        [InlineData(NodeStatus.Busy, 0, "updating liveJob")]
        [InlineData(NodeStatus.Available, 30, "liveJob")]
        [InlineData(NodeStatus.Available, 0, "")]
        [InlineData(NodeStatus.Available, 0, "otherJob")]
        public void NodeStatus_Table(NodeStatus expected, int? silentSeconds, string change)
        {
            NodeStatusOptions nodeStatusOptions = new() { MinimumVersion = "0.1.3", MinimumWindowsBuild = 26100, ServerStartedAt = now.AddSeconds(change.Contains("serverStarted", StringComparison.Ordinal) ? -100 : -100000) };

            Assert.Equal(expected, Machine(silentSeconds, change).NodeStatus(Jobs(change), nodeStatusOptions, false, now));
        }

        /// <summary>
        /// Verifies that a machine running a job is Available while its node says it is idle, that is while it has room left, and Busy once the node says it takes nothing more, whatever the reason.
        /// </summary>
        /// <param name="expected">The expected status.</param>
        /// <param name="nodeState">The state the node reports.</param>
        /// <param name="nodeBusyReason">The reason the node reports.</param>
        /// <param name="nodeJobStatus">The status of the job the machine holds.</param>
        [Theory]
        [InlineData(NodeStatus.Available, NodeState.Idle, NodeBusyReason.Undefined, NodeJobStatus.Claimed)]
        [InlineData(NodeStatus.Available, NodeState.Idle, NodeBusyReason.Undefined, NodeJobStatus.Running)]
        [InlineData(NodeStatus.Available, NodeState.Idle, NodeBusyReason.Undefined, NodeJobStatus.CancelRequested)]
        [InlineData(NodeStatus.Busy, NodeState.Busy, NodeBusyReason.BudgetFull, NodeJobStatus.Running)]
        [InlineData(NodeStatus.Busy, NodeState.Busy, NodeBusyReason.OtherWindowsUser, NodeJobStatus.Running)]
        [InlineData(NodeStatus.Busy, NodeState.Busy, NodeBusyReason.LowMemory, NodeJobStatus.Running)]
        public void NodeStatus_RunningJob(NodeStatus expected, NodeState nodeState, NodeBusyReason nodeBusyReason, NodeJobStatus nodeJobStatus)
        {
            JsonObject jsonObject = Machine(0, "").ToJsonObject()!;
            jsonObject["State"] = (int)nodeState;
            jsonObject["BusyReason"] = (int)nodeBusyReason;

            Assert.Equal(expected, new Classes.Node(jsonObject).NodeStatus([Job(nodeJobStatus, 0)], null, false, now));
        }

        /// <summary>
        /// Verifies the boundaries: 55 s with the default long-poll and 45 s without it, the 180 s after a server start, and that a held heartbeat counts as hearing from the machine now.
        /// </summary>
        [Fact]
        public void NodeStatus_Boundaries()
        {
            NodeStatusOptions nodeStatusOptions = new();
            Assert.Equal(NodeStatus.Available, Machine(55, "").NodeStatus(null, nodeStatusOptions, false, now));
            Assert.Equal(NodeStatus.Unavailable, Machine(56, "").NodeStatus(null, nodeStatusOptions, false, now));
            Assert.Equal(NodeStatus.Available, Machine(56, "").NodeStatus(null, nodeStatusOptions, true, now));
            Assert.Equal(NodeStatus.Available, Machine(56, "").NodeStatus(Jobs("liveJob"), nodeStatusOptions, true, now));

            nodeStatusOptions.MaxWaitSeconds = 0;
            Assert.Equal(NodeStatus.Available, Machine(45, "").NodeStatus(null, nodeStatusOptions, false, now));
            Assert.Equal(NodeStatus.Unavailable, Machine(46, "").NodeStatus(null, nodeStatusOptions, false, now));

            nodeStatusOptions.ServerStartedAt = now.AddSeconds(-179);
            Assert.Equal(NodeStatus.CheckingConnection, Machine(180, "").NodeStatus(null, nodeStatusOptions, false, now));
            Assert.Equal(NodeStatus.Unavailable, Machine(179, "").NodeStatus(null, nodeStatusOptions, false, now));
            nodeStatusOptions.ServerStartedAt = now.AddSeconds(-180);
            Assert.Equal(NodeStatus.Unavailable, Machine(181, "").NodeStatus(null, nodeStatusOptions, false, now));

            Assert.Equal(NodeStatus.Undefined, ((Classes.Node?)null).NodeStatus(null, null, true, now));
            Assert.Equal(NodeStatus.Available, Machine(0, "").NodeStatus(null, null, false, now));
        }

        /// <summary>
        /// Verifies that versions are compared as numbers with a missing part as 0, and that an unreadable one is never supported.
        /// </summary>
        /// <param name="version">The version.</param>
        /// <param name="minimumVersion">The minimum version.</param>
        /// <param name="expected">The expected answer.</param>
        [Theory]
        [InlineData("0.1.10", "0.1.9", true)]
        [InlineData("0.1.9", "0.1.10", false)]
        [InlineData("1.0", "1.0.0", true)]
        [InlineData("1.0.0.1", "1.0.1", false)]
        [InlineData("0.1.0", null, true)]
        [InlineData(null, null, false)]
        [InlineData("latest", "0.1.0", false)]
        [InlineData("0.1.0", "latest", false)]
        public void IsVersionSupported_Cases(string? version, string? minimumVersion, bool expected)
        {
            Assert.Equal(expected, Query.IsVersionSupported(version, minimumVersion));
        }

        /// <summary>
        /// Verifies that a job whose lease ran out gets the status the sweep will store, only after the lease and only outside the time after a server start.
        /// </summary>
        [Fact]
        public void NodeJobStatus_Lease()
        {
            Assert.Equal(NodeJobStatus.Running, Job(NodeJobStatus.Running, 120).NodeJobStatus(now, 120));
            Assert.Equal(NodeJobStatus.Interrupted, Job(NodeJobStatus.Running, 121).NodeJobStatus(now, 120));
            Assert.Equal(NodeJobStatus.Interrupted, Job(NodeJobStatus.Claimed, 121).NodeJobStatus(now, 120));
            Assert.Equal(NodeJobStatus.Running, Job(NodeJobStatus.Running, 121).NodeJobStatus(now, 120, now.AddSeconds(1)));
            Assert.Equal(NodeJobStatus.Interrupted, Job(NodeJobStatus.Running, 121).NodeJobStatus(now, 120, now));
            Assert.Equal(NodeJobStatus.Canceled, Job(NodeJobStatus.CancelRequested, 121, NodeJobReason.User).NodeJobStatus(now, 120));
            Assert.Equal(NodeJobStatus.Queued, Job(NodeJobStatus.CancelRequested, 121, NodeJobReason.HandedBack).NodeJobStatus(now, 120));
            Assert.Equal(NodeJobStatus.Succeeded, Job(NodeJobStatus.Succeeded, 121).NodeJobStatus(now, 120));
            Assert.Equal(NodeJobStatus.Queued, Job(NodeJobStatus.Queued, 121).NodeJobStatus(now, 120));
            Assert.Equal(NodeJobStatus.Undefined, ((NodeJob?)null).NodeJobStatus(now, 120));
        }

        /// <summary>
        /// Verifies the load levels at their boundaries, and that a value outside 0-100 is no value.
        /// </summary>
        /// <param name="cpuPercent">The reported load.</param>
        /// <param name="expected">The expected level.</param>
        [Theory]
        [InlineData(null, NodeLoadLevel.Undefined)]
        [InlineData(-1, NodeLoadLevel.Undefined)]
        [InlineData(0, NodeLoadLevel.Low)]
        [InlineData(59, NodeLoadLevel.Low)]
        [InlineData(60, NodeLoadLevel.Elevated)]
        [InlineData(84, NodeLoadLevel.Elevated)]
        [InlineData(85, NodeLoadLevel.High)]
        [InlineData(100, NodeLoadLevel.High)]
        [InlineData(101, NodeLoadLevel.Undefined)]
        public void NodeLoadLevel_Boundaries(int? cpuPercent, NodeLoadLevel expected)
        {
            Assert.Equal(expected, Query.NodeLoadLevel(cpuPercent));
            Assert.Equal(expected == NodeLoadLevel.Undefined ? null : cpuPercent, Query.CpuPercent(cpuPercent));
        }

        /// <summary>
        /// Verifies that no load is shown beside a status that means the last value is old.
        /// </summary>
        [Fact]
        public void CpuPercent_Status()
        {
            Classes.Node node = Machine(0, "");
            foreach (NodeStatus nodeStatus in Enum.GetValues<NodeStatus>())
            {
                bool isHidden = nodeStatus is NodeStatus.Undefined or NodeStatus.Removed or NodeStatus.Pending or NodeStatus.CheckingConnection or NodeStatus.Unavailable or NodeStatus.UnavailableJobWaiting or NodeStatus.BusyConnectionDelayed;
                Assert.Equal(isHidden ? null : 62, node.CpuPercent(nodeStatus));
            }
        }

        /// <summary>
        /// Verifies that a held heartbeat counts as hearing from the machine now: far beyond the silence limit the same machine reads Available only while its heartbeat is held, and a held heartbeat never shows the "connection delayed" of a live job.
        /// <para>NodeStatus_Boundaries pins the exact 55/56-second boundary of the silence limit; this one proves the rule away from the boundary and the held side of the "connection delayed" pair.</para>
        /// </summary>
        [Fact]
        public void NodeStatus_HeartbeatHeld()
        {
            NodeStatusOptions nodeStatusOptions = new();

            // Beyond maxWaitSeconds + 3 x nextHeartbeatSeconds only the held heartbeat keeps the machine Available.
            Assert.Equal(NodeStatus.Unavailable, Machine(3600, "").NodeStatus(null, nodeStatusOptions, false, now));
            Assert.Equal(NodeStatus.Available, Machine(3600, "").NodeStatus(null, nodeStatusOptions, true, now));

            // While held, a live job is never shown as "connection delayed".
            Assert.Equal(NodeStatus.BusyConnectionDelayed, Machine(40, "liveJob").NodeStatus(Jobs("liveJob"), nodeStatusOptions, false, now));
            Assert.Equal(NodeStatus.Available, Machine(40, "liveJob").NodeStatus(Jobs("liveJob"), nodeStatusOptions, true, now));
        }

        /// <summary>
        /// Verifies the 180-second grace after a server start: a machine that was silent before the start reads CheckingConnection while the grace runs and Unavailable past it, a held heartbeat is a live connection that the grace never masks, and a machine heard after the start is not waiting for the check.
        /// <para>NodeStatus_Boundaries pins the exact 180th second of the grace; this one proves the rule away from the boundary.</para>
        /// </summary>
        [Fact]
        public void NodeStatus_ServerStartGrace()
        {
            NodeStatusOptions nodeStatusOptions = new();

            // Within the grace a machine silent since before the start is still being checked.
            nodeStatusOptions.ServerStartedAt = now.AddSeconds(-60);
            Assert.Equal(NodeStatus.CheckingConnection, Machine(120, "").NodeStatus(null, nodeStatusOptions, false, now));

            // A held heartbeat is a live connection: the grace never masks it.
            Assert.Equal(NodeStatus.Available, Machine(120, "").NodeStatus(null, nodeStatusOptions, true, now));

            // Past the grace the same silence reads Unavailable.
            nodeStatusOptions.ServerStartedAt = now.AddSeconds(-300);
            Assert.Equal(NodeStatus.Unavailable, Machine(120, "").NodeStatus(null, nodeStatusOptions, false, now));

            // A machine heard after the start is not waiting for the connection check.
            nodeStatusOptions.ServerStartedAt = now.AddSeconds(-60);
            Assert.Equal(NodeStatus.Available, Machine(30, "").NodeStatus(null, nodeStatusOptions, false, now));
        }

        private static Classes.Node Machine(int? silentSeconds, string change)
        {
            bool has(string text) => Array.IndexOf(change.Split(' '), text) >= 0;

            JsonObject jsonObject = new()
            {
                ["Id"] = nodeId,
                ["AppVersion"] = has("oldVersion") ? "0.1.2" : has("badVersion") ? "new" : "0.1.3",
                ["SandboxOk"] = has("sandboxUnknown") ? null : !has("sandboxFailed"),
                ["State"] = (int)(has("paused") ? NodeState.Paused : has("busy") ? NodeState.Busy : has("updating") ? NodeState.Updating : NodeState.Idle),
                ["CpuPercent"] = 62,
                ["LastSeenAt"] = silentSeconds is null ? null : now.AddSeconds(-silentSeconds.Value),
                ["RevokedAt"] = has("revoked") ? now : null,
                ["Specification"] = new NodeSpecification(null, null, null, null, null, has("unknownWindows") ? null : has("oldWindows") ? 22631 : 26100, null, null, null, null).ToJsonObject(),
            };

            Classes.Node result = new(jsonObject);
            Assert.Equal(nodeId, result.Id);
            Assert.Equal(silentSeconds is null, result.LastSeenAt is null);
            return result;
        }

        private static NodeJob[] Jobs(string change)
        {
            return change switch
            {
                _ when change.Contains("interruptedJob", StringComparison.Ordinal) => [Job(NodeJobStatus.Interrupted, 300)],
                _ when change.Contains("expiredJob", StringComparison.Ordinal) => [Job(NodeJobStatus.Running, 300)],
                _ when change.Contains("liveJob", StringComparison.Ordinal) => [Job(NodeJobStatus.Claimed, 40)],
                _ when change.Contains("otherJob", StringComparison.Ordinal) => [Job(NodeJobStatus.Running, 0, claimedNodeId: Guid.NewGuid())],
                _ => [],
            };
        }

        private static NodeJob Job(NodeJobStatus nodeJobStatus, int claimedSeconds, NodeJobReason nodeJobReason = NodeJobReason.Undefined, Guid? claimedNodeId = null)
        {
            return new NodeJob(new JsonObject { ["Status"] = (int)nodeJobStatus, ["Reason"] = (int)nodeJobReason, ["ClaimedNodeId"] = claimedNodeId ?? nodeId, ["ClaimedAt"] = now.AddSeconds(-claimedSeconds) });
        }
    }
}
