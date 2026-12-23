using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the budget of 06 §3.2: threads and memory rounded down, the disk the free space less what stays free, at most the data limit and never below zero.
        /// </summary>
        [Theory]
        [InlineData(32, 65536, 200, 75, 60, 24, 39321, 50)]
        [InlineData(3, 1001, 70, 33, 50, 0, 500, 50)]
        [InlineData(3, 1001, 69, 34, 99, 1, 990, 49)]
        [InlineData(8, 16384, 20, 75, 60, 6, 9830, 0)]
        [InlineData(8, 16384, 21, 75, 60, 6, 9830, 1)]
        [InlineData(8, 16384, 0, 100, 100, 8, 16384, 0)]
        [InlineData(256, 4194304, 200, 100, 100, 256, 4194304, 50)]
        public void NodeMachineRules_NodeBudget(int logicalProcessors, int memoryMiB, int freeDiskGiB, int maxCpuPercent, int maxMemoryPercent, int threads, int memoryMiB_Budget, int diskGiB)
        {
            NodeSettingOptions nodeSettingOptions = new() { MaxCpuPercent = maxCpuPercent, MaxMemoryPercent = maxMemoryPercent };

            NodeBudget nodeBudget = Query.NodeBudget(nodeSettingOptions, Specification(logicalProcessors, memoryMiB, freeDiskGiB));

            Assert.Equal(threads, nodeBudget.Threads);
            Assert.Equal(memoryMiB_Budget, nodeBudget.MemoryMiB);
            Assert.Equal(diskGiB, nodeBudget.DiskGiB);
            Assert.Equal(0, nodeBudget.MaxConcurrentJobs);
        }

        /// <summary>
        /// Verifies that a value the machine or the settings do not determine stays null instead of becoming zero.
        /// </summary>
        [Fact]
        public void NodeMachineRules_NodeBudgetUnknownValues()
        {
            NodeBudget nodeBudget = Query.NodeBudget(new NodeSettingOptions() { MaxConcurrentJobs = 3 }, null);
            Assert.Null(nodeBudget.Threads);
            Assert.Null(nodeBudget.MemoryMiB);
            Assert.Null(nodeBudget.DiskGiB);
            Assert.Equal(3, nodeBudget.MaxConcurrentJobs);

            nodeBudget = Query.NodeBudget(new NodeSettingOptions(), Specification(null, null, null));
            Assert.Null(nodeBudget.Threads);
            Assert.Null(nodeBudget.MemoryMiB);
            Assert.Null(nodeBudget.DiskGiB);

            nodeBudget = Query.NodeBudget(null, Specification(32, 65536, 200));
            Assert.Null(nodeBudget.Threads);
            Assert.Null(nodeBudget.MemoryMiB);
            Assert.Null(nodeBudget.DiskGiB);
            Assert.Null(nodeBudget.MaxConcurrentJobs);
        }

        /// <summary>
        /// Verifies the order of the reasons: a pause, then the battery, the user, the free memory and the budget.
        /// </summary>
        [Fact]
        public void NodeMachineRules_NodeActivityPrecedence()
        {
            NodeSettingOptions nodeSettingOptions = new() { Paused = true, OnlyWhenIdle = true };
            NodeBudget nodeBudget = new(0, 0, 0, 0);

            Assert.Equal((NodeState.Paused, NodeBusyReason.Undefined), Query.NodeActivity(nodeSettingOptions, true, TimeSpan.Zero, 0, nodeBudget));

            nodeSettingOptions.Paused = false;
            Assert.Equal((NodeState.Busy, NodeBusyReason.OnBattery), Query.NodeActivity(nodeSettingOptions, true, TimeSpan.Zero, 0, nodeBudget));
            Assert.Equal((NodeState.Busy, NodeBusyReason.UserActive), Query.NodeActivity(nodeSettingOptions, false, TimeSpan.Zero, 0, nodeBudget));

            nodeSettingOptions.RunOnBattery = true;
            Assert.Equal((NodeState.Busy, NodeBusyReason.UserActive), Query.NodeActivity(nodeSettingOptions, true, TimeSpan.Zero, 0, nodeBudget));
            Assert.Equal((NodeState.Busy, NodeBusyReason.LowMemory), Query.NodeActivity(nodeSettingOptions, true, TimeSpan.FromHours(1), 0, nodeBudget));
            Assert.Equal((NodeState.Busy, NodeBusyReason.BudgetFull), Query.NodeActivity(nodeSettingOptions, true, TimeSpan.FromHours(1), 8192, nodeBudget));
            Assert.Equal((NodeState.Idle, NodeBusyReason.Undefined), Query.NodeActivity(nodeSettingOptions, true, TimeSpan.FromHours(1), 8192, new NodeBudget(1, 1, 0, 0)));
        }

        /// <summary>
        /// Verifies the boundaries of the idle time, the free memory and the budget, and what an unknown value means.
        /// </summary>
        [Fact]
        public void NodeMachineRules_NodeActivityBoundaries()
        {
            NodeSettingOptions nodeSettingOptions = new() { OnlyWhenIdle = true };

            Assert.Equal(NodeBusyReason.UserActive, Query.NodeActivity(nodeSettingOptions, false, TimeSpan.FromMinutes(5) - TimeSpan.FromMilliseconds(1), 8192, null).NodeBusyReason);
            Assert.Equal(NodeState.Idle, Query.NodeActivity(nodeSettingOptions, false, TimeSpan.FromMinutes(5), 8192, null).NodeState);

            // An unknown idle time never counts as idle.
            Assert.Equal(NodeBusyReason.UserActive, Query.NodeActivity(nodeSettingOptions, false, null, 8192, null).NodeBusyReason);

            nodeSettingOptions = new();
            Assert.Equal(NodeBusyReason.LowMemory, Query.NodeActivity(nodeSettingOptions, false, TimeSpan.Zero, 4095, null).NodeBusyReason);
            Assert.Equal(NodeState.Idle, Query.NodeActivity(nodeSettingOptions, false, TimeSpan.Zero, 4096, null).NodeState);

            // Unknown battery, memory and budget keep nobody busy.
            Assert.Equal(NodeState.Idle, Query.NodeActivity(nodeSettingOptions, null, null, null, null).NodeState);
            Assert.Equal(NodeState.Idle, Query.NodeActivity(nodeSettingOptions, false, null, 8192, new NodeBudget(null, null, null, null)).NodeState);
            Assert.Equal(NodeBusyReason.BudgetFull, Query.NodeActivity(nodeSettingOptions, false, null, 8192, new NodeBudget(0, 100, 0, 0)).NodeBusyReason);
            Assert.Equal(NodeBusyReason.BudgetFull, Query.NodeActivity(nodeSettingOptions, false, null, 8192, new NodeBudget(1, 0, 0, 0)).NodeBusyReason);
        }

        /// <summary>
        /// Verifies the sentence about what the machine gives, and that it is left out while a number is unknown.
        /// </summary>
        [Fact]
        public void NodeMachineRules_BudgetText()
        {
            NodeSpecification nodeSpecification = Specification(32, 65536, 200);

            Assert.Equal("DiGi Node may use up to 24 of 32 threads, 38 GB of memory and 50 GB of disk.", Query.BudgetText(Query.NodeBudget(new NodeSettingOptions(), nodeSpecification), nodeSpecification));
            Assert.Null(Query.BudgetText(null, nodeSpecification));
            Assert.Null(Query.BudgetText(new NodeBudget(24, 39321, 50, 0), null));
            Assert.Null(Query.BudgetText(new NodeBudget(null, 39321, 50, 0), nodeSpecification));
            Assert.Null(Query.BudgetText(new NodeBudget(24, null, 50, 0), nodeSpecification));
            Assert.Null(Query.BudgetText(new NodeBudget(24, 39321, null, 0), nodeSpecification));
        }

        /// <summary>
        /// Verifies the hold and the pause of every state: long poll only while idle, 5 s when the budget is full, otherwise the interval of the server clamped to 1-300 with 15 for none.
        /// </summary>
        [Theory]
        [InlineData(NodeState.Idle, NodeBusyReason.Undefined, 10, 15, 10, 0)]
        [InlineData(NodeState.Idle, NodeBusyReason.Undefined, 1, 15, 1, 0)]
        [InlineData(NodeState.Idle, NodeBusyReason.Undefined, 61, 15, 60, 0)]
        [InlineData(NodeState.Idle, NodeBusyReason.Undefined, 0, 15, 0, 15)]
        [InlineData(NodeState.Idle, NodeBusyReason.Undefined, -1, 0, 0, 15)]
        [InlineData(NodeState.Busy, NodeBusyReason.BudgetFull, 10, 60, 0, 5)]
        [InlineData(NodeState.Busy, NodeBusyReason.UserActive, 10, 15, 0, 15)]
        [InlineData(NodeState.Paused, NodeBusyReason.Undefined, 10, 20, 0, 20)]
        [InlineData(NodeState.Paused, NodeBusyReason.Undefined, 10, -5, 0, 15)]
        [InlineData(NodeState.Paused, NodeBusyReason.Undefined, 10, 300, 0, 300)]
        [InlineData(NodeState.Paused, NodeBusyReason.Undefined, 10, 86400, 0, 300)]
        public void NodeMachineRules_HeartbeatTiming(NodeState nodeState, NodeBusyReason nodeBusyReason, int maxWaitSeconds, int nextHeartbeatSeconds, int waitSeconds, int pauseSeconds)
        {
            (int WaitSeconds, TimeSpan Pause) timing = Query.HeartbeatTiming(nodeState, nodeBusyReason, maxWaitSeconds, nextHeartbeatSeconds);

            Assert.Equal(waitSeconds, timing.WaitSeconds);
            Assert.Equal(TimeSpan.FromSeconds(pauseSeconds), timing.Pause);
        }

        /// <summary>
        /// Verifies the Windows rules of 09 §6.1: a Windows 11 64-bit client to run at all; a build below the minimum of the server, or one that cannot be read once a minimum is known, gets no jobs.
        /// </summary>
        [Fact]
        public void NodeMachineRules_WindowsVersion()
        {
            Assert.True(Query.IsWindowsSupported(new Version(10, 0, 22000), true, "Client"));
            Assert.True(Query.IsWindowsSupported(new Version(10, 0, 26300, 0), true, null));
            Assert.False(Query.IsWindowsSupported(new Version(10, 0, 21999), true, "Client"));
            Assert.False(Query.IsWindowsSupported(new Version(10, 0, 19045), true, "Client"));
            Assert.False(Query.IsWindowsSupported(new Version(10, 0, 26100), false, "Client"));
            Assert.False(Query.IsWindowsSupported(null, true, "Client"));

            // A server edition is refused whatever its build.
            foreach (string installationType in new string[] { "Server", "Server Core", "server" })
            {
                Assert.False(Query.IsWindowsSupported(new Version(10, 0, 26100), true, installationType));
            }

            Assert.False(Query.IsWindowsTooOld(26100, 26100));
            Assert.False(Query.IsWindowsTooOld(26101, 26100));
            Assert.True(Query.IsWindowsTooOld(26099, 26100));
            Assert.True(Query.IsWindowsTooOld(null, 26100));
            Assert.False(Query.IsWindowsTooOld(null, null));
            Assert.False(Query.IsWindowsTooOld(22000, null));
        }

        /// <summary>
        /// Verifies that the warning about quality updates starts after 60 days and that an unknown or future date gives none.
        /// </summary>
        [Fact]
        public void NodeMachineRules_WindowsUpdateAge()
        {
            DateTimeOffset now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

            Assert.False(Query.IsWindowsUpdateOld(now - TimeSpan.FromDays(60), now));
            Assert.True(Query.IsWindowsUpdateOld(now - TimeSpan.FromDays(60) - TimeSpan.FromSeconds(1), now));
            Assert.False(Query.IsWindowsUpdateOld(now + TimeSpan.FromDays(1), now));
            Assert.False(Query.IsWindowsUpdateOld(null, now));
        }

        /// <summary>
        /// Verifies the connection state from the session and the heartbeats.
        /// </summary>
        [Theory]
        [InlineData(NodeSessionState.NotPaired, true, true, NodeSessionState.NotPaired)]
        [InlineData(NodeSessionState.Refused, true, false, NodeSessionState.Refused)]
        [InlineData(NodeSessionState.UpdateRequired, false, false, NodeSessionState.UpdateRequired)]
        [InlineData(NodeSessionState.Connected, false, false, NodeSessionState.Offline)]
        [InlineData(NodeSessionState.Connected, false, true, NodeSessionState.Offline)]
        [InlineData(NodeSessionState.Connected, true, true, NodeSessionState.UpdateRequired)]
        [InlineData(NodeSessionState.Offline, true, false, NodeSessionState.Connected)]
        [InlineData(NodeSessionState.Offline, null, false, NodeSessionState.Offline)]
        [InlineData(NodeSessionState.Connected, null, false, NodeSessionState.Connected)]
        public void NodeMachineRules_ConnectionState(NodeSessionState nodeSessionState, bool? isDelivered, bool isUpdateRequired, NodeSessionState expected)
        {
            Assert.Equal(expected, Query.ConnectionState(nodeSessionState, isDelivered, isUpdateRequired));
        }

        /// <summary>
        /// Verifies the tray state of a machine with something to say: a pause first, then the connection, an old Windows and the reason it is busy.
        /// </summary>
        [Theory]
        [InlineData(NodeSessionState.Connected, true, true, NodeBusyReason.OnBattery, NodeTrayState.Paused)]
        [InlineData(NodeSessionState.Connected, false, true, NodeBusyReason.OnBattery, NodeTrayState.WindowsTooOld)]
        [InlineData(NodeSessionState.Connected, false, false, NodeBusyReason.OnBattery, NodeTrayState.Busy)]
        [InlineData(NodeSessionState.Connected, false, false, NodeBusyReason.Undefined, NodeTrayState.Available)]
        [InlineData(NodeSessionState.Offline, false, true, NodeBusyReason.LowMemory, NodeTrayState.Disconnected)]
        [InlineData(NodeSessionState.UpdateRequired, false, true, NodeBusyReason.LowMemory, NodeTrayState.UpdateAvailable)]
        [InlineData(NodeSessionState.NotPaired, false, true, NodeBusyReason.LowMemory, NodeTrayState.NotPaired)]
        public void NodeMachineRules_TrayState(NodeSessionState nodeSessionState, bool paused, bool isWindowsTooOld, NodeBusyReason nodeBusyReason, NodeTrayState expected)
        {
            Assert.Equal(expected, Query.TrayState(nodeSessionState, paused, isWindowsTooOld, nodeBusyReason));
        }

        /// <summary>
        /// Verifies that every busy reason has a short text and a sentence, that a pause comes first and that the new states have a text and a dot.
        /// </summary>
        [Fact]
        public void NodeMachineRules_Texts()
        {
            NodeSettingOptions nodeSettingOptions = new() { MinFreeMemoryGiB = 7 };

            foreach (NodeBusyReason nodeBusyReason in Enum.GetValues<NodeBusyReason>())
            {
                if (nodeBusyReason == NodeBusyReason.Undefined)
                {
                    Assert.Null(Query.ActivityText(nodeSettingOptions, nodeBusyReason));
                    continue;
                }

                Assert.False(string.IsNullOrWhiteSpace(Query.ActivityText(nodeSettingOptions, nodeBusyReason)));
                Assert.StartsWith("Busy: ", Query.StateText(nodeBusyReason));
            }

            Assert.Contains("7 GB", Query.ActivityText(nodeSettingOptions, NodeBusyReason.LowMemory));
            Assert.Null(Query.ActivityText(null, NodeBusyReason.OnBattery));

            Assert.Contains("Sending results", Query.ActivityText(nodeSettingOptions, NodeBusyReason.Undefined, isSending: true));
            Assert.Contains("battery", Query.ActivityText(nodeSettingOptions, NodeBusyReason.OnBattery, isSending: true));

            nodeSettingOptions.Paused = true;
            Assert.StartsWith("Paused", Query.ActivityText(nodeSettingOptions, NodeBusyReason.OnBattery));

            Assert.Equal("Busy", Query.StateText(NodeTrayState.Busy));
            Assert.Equal("Windows too old", Query.StateText(NodeTrayState.WindowsTooOld));
            Assert.NotNull(Query.IndicatorColor(NodeTrayState.Busy));
            Assert.NotNull(Query.IndicatorColor(NodeTrayState.WindowsTooOld));
        }

        private static NodeSpecification Specification(int? logicalProcessors, int? memoryMiB, int? freeDiskGiB)
        {
            return new NodeSpecification(new CpuSpecification(null, null, logicalProcessors, null), memoryMiB, null, freeDiskGiB, null, null, null, null, null, null);
        }
    }
}
