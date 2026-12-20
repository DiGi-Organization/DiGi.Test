using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies every setting against the tables of the design: key, default, range and who may set it (E everybody, A one account, U the user, M only at the machine).
        /// </summary>
        [Fact]
        public void NodeSettingDefinitions_MatchDesign()
        {
            string[] expected =
            [
                "nodes.maxPerAccount 10 1 100 EA", "nodes.maxMembers 20 1 100 E", "jobs.maxActive 20 1 200 EA", "jobs.maxPerHour 60 1 1000 EA", "jobs.waitingDays 7 2 30 E", "jobs.resumeWindowMinutes 10 5 30 E", "jobs.resumeLimitHours 24 1 168 E",
                "workflows.maxRunning 5 1 20 EA", "workflows.maxJobsPerStep 2000 10 10000 E", "workflows.deadlineDays 7 1 30 E", "packages.oldVersionDays 30 0 180 E", "trial.elements 3 1 10 E", "setups.maxPerAccount 50 1 500 EA", "estimates.maxPerHour 60 10 600 E", "explorer.maxVariants 200 10 2000 EA", "scripts.maxCompilesPerHour 30 1 60 EA",
                "artifacts.quotaGB 20 1 1000 EA", "artifacts.totalGB 100 10 10000 E", "artifacts.floorGB 50 20 1000 E", "artifacts.floorPercent 10 5 50 E", "steps.cpuPercent 25 5 50 E", "steps.maxWaiting 20 1 100 E", "heartbeat.maxWaitSeconds 10 0 60 E", "heartbeat.nextSeconds 15 5 60 E", "results.spotCheckPercent 2 2 100 E", "results.spotCheckMinimum 5 5 100 E",
                "retention.jobDays 90 30 365 EU", "retention.outputDays 90 14 365 EU", "retention.intermediateDays 7 1 30 E", "retention.eventDays 90 30 365 E",
                "notify.longJobMinutes 30 5 720 U", "notify.cannotStartMinutes 2 2 60 U", "ai.approvalHours 24 1 72 U",
                "MaxCpuPercent 75 10 90 M", "MaxMemoryPercent 60 10 80 M", "MinFreeMemoryGiB 4 2 64 M", "MaxDataDiskGiB 50 10 2000 M", "MinFreeDiskGiB 20 20 500 M", "PackageCacheGiB 2 1 50 M", "ArtifactCacheGiB 5 1 500 M", "MaxConcurrentJobs 0 0 64 M", "IdleMinutes 5 1 60 M", "InUseCpuPercent 10 5 50 M", "StopOnBatteryPercent 30 20 80 M", "QuietWhileWorking 0 0 1 M", "LogDays 14 7 90 M",
            ];

            List<NodeSettingDefinition> nodeSettingDefinitions = Create.NodeSettingDefinitions();

            Assert.Equal(expected, nodeSettingDefinitions.Select(x => $"{x.Key} {x.DefaultValue} {x.Minimum} {x.Maximum} {(x.NodeSettingSources!.Count == 0 ? "M" : string.Concat(x.NodeSettingSources.Select(y => y == NodeSettingSource.Platform ? "E" : y == NodeSettingSource.Account ? "A" : "U")))}"));
            Assert.Equal(nodeSettingDefinitions.Count, nodeSettingDefinitions.Select(x => x.Key).Distinct().Count());
            Assert.All(nodeSettingDefinitions, x => Assert.InRange(x.DefaultValue, x.Minimum, x.Maximum));
            Assert.All(nodeSettingDefinitions, x => Assert.False(string.IsNullOrWhiteSpace(x.Unit)));
            Assert.Equal(["notify.longJobMinutes", "notify.cannotStartMinutes", "ai.approvalHours"], nodeSettingDefinitions.Where(x => x.IsFreeChoice).Select(x => x.Key));
        }

        /// <summary>
        /// Verifies which value counts and which level it comes from.
        /// </summary>
        /// <param name="key">The setting.</param>
        /// <param name="platformValue">The stored value for everybody.</param>
        /// <param name="accountValue">The stored value for the account.</param>
        /// <param name="userValue">The stored own value.</param>
        /// <param name="value">The expected value.</param>
        /// <param name="allowed">The expected allowed value.</param>
        /// <param name="nodeSettingSource">The expected level.</param>
        /// <param name="isOutOfRange">The expected answer whether a value was outside its range.</param>
        [Theory]
        [InlineData("jobs.maxActive", null, null, null, 20, 20, NodeSettingSource.Undefined, false)]
        [InlineData("jobs.maxActive", 30, null, null, 30, 30, NodeSettingSource.Platform, false)]
        [InlineData("jobs.maxActive", 30, 50, null, 50, 50, NodeSettingSource.Account, false)]
        [InlineData("jobs.maxActive", 30, 5, null, 5, 5, NodeSettingSource.Account, false)]
        [InlineData("jobs.maxActive", 999, null, null, 200, 200, NodeSettingSource.Platform, true)]
        [InlineData("jobs.maxActive", null, 0, null, 1, 1, NodeSettingSource.Account, true)]
        [InlineData("jobs.maxActive", null, null, 5, 20, 20, NodeSettingSource.Undefined, false)]
        [InlineData("nodes.maxMembers", null, 100, null, 20, 20, NodeSettingSource.Undefined, false)]
        [InlineData("retention.jobDays", null, null, 14, 14, 90, NodeSettingSource.User, false)]
        [InlineData("retention.jobDays", null, null, 13, 14, 90, NodeSettingSource.User, true)]
        [InlineData("retention.jobDays", 60, null, 30, 30, 60, NodeSettingSource.User, false)]
        [InlineData("retention.jobDays", 60, null, 60, 60, 60, NodeSettingSource.Platform, false)]
        [InlineData("retention.jobDays", 60, null, 90, 60, 60, NodeSettingSource.Platform, false)]
        [InlineData("retention.jobDays", 14, null, null, 30, 30, NodeSettingSource.Platform, true)]
        [InlineData("notify.longJobMinutes", null, null, 60, 60, 30, NodeSettingSource.User, false)]
        [InlineData("notify.longJobMinutes", 10, null, null, 30, 30, NodeSettingSource.Undefined, false)]
        [InlineData("MaxCpuPercent", 90, 90, 90, 75, 75, NodeSettingSource.Undefined, false)]
        public void NodeSettingResult_Cases(string key, int? platformValue, int? accountValue, int? userValue, int value, int allowed, NodeSettingSource nodeSettingSource, bool isOutOfRange)
        {
            NodeSettingResult? nodeSettingResult = Query.NodeSettingResult(key, platformValue, accountValue, userValue);

            Assert.NotNull(nodeSettingResult);
            Assert.Equal((value, allowed, nodeSettingSource, isOutOfRange), (nodeSettingResult.Value, nodeSettingResult.Allowed, nodeSettingResult.Source, nodeSettingResult.IsOutOfRange));
            Assert.Equal((platformValue, accountValue, userValue), (nodeSettingResult.PlatformValue, nodeSettingResult.AccountValue, nodeSettingResult.UserValue));
        }

        /// <summary>
        /// Verifies that an unknown key has no result, also one that differs only in case.
        /// </summary>
        [Fact]
        public void NodeSettingResult_UnknownKey()
        {
            Assert.Null(Query.NodeSettingResult("jobs.unknown", 1, 1, 1));
            Assert.Null(Query.NodeSettingResult("JOBS.MAXACTIVE", 1, 1, 1));
            Assert.Null(Query.NodeSettingResult((string?)null, 1, 1, 1));
        }
    }
}
