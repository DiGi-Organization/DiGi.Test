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
        /// Verifies which verified packages this version of the worker refuses, and that the signed manifest limits the memory whatever the server says.
        /// </summary>
        /// <param name="packageKind">The kind of the package.</param>
        /// <param name="capability">Its capability, or null for none.</param>
        /// <param name="memoryMaxMiB">Its signed upper end of the memory, or null.</param>
        /// <param name="memoryMiB_Job">The memory limit the server gave the job, or null.</param>
        /// <param name="message">A part of the expected reason, or null when the job may run.</param>
        [Theory]
        [InlineData(PackageKind.Task, null, null, null, null)]
        [InlineData(PackageKind.Task, "gpu", null, 4096, null)]
        [InlineData(PackageKind.Task, null, null, 1024, null)]
        [InlineData(PackageKind.Task, null, null, 4097, "memory limit of the job")]
        [InlineData(PackageKind.Task, null, 8192, 8192, null)]
        [InlineData(PackageKind.Task, null, 8192, 8193, "memory limit of the job")]
        [InlineData(PackageKind.Task, null, null, 0, "memory limit of the job")]
        [InlineData(PackageKind.Task, "gis.read", null, 4096, "data route")]
        [InlineData(PackageKind.Task, "files.read.user-picked", null, 4096, "data route")]
        [InlineData(PackageKind.Step, null, null, 4096, null)]
        [InlineData(PackageKind.Step, null, null, 4097, "memory limit of the job")]
        [InlineData(PackageKind.Library, null, null, 4096, "nothing to run")]
        [InlineData(PackageKind.Tool, null, null, 4096, "nothing to run")]
        public void NodeWorker_RejectionMessage(PackageKind packageKind, string? capability, int? memoryMaxMiB, int? memoryMiB_Job, string? message)
        {
            PackageManifest packageManifest = WorkerManifest(packageKind, capability, new PackageLimits(60, 4096, memoryMaxMiB, null));

            string? result = Query.WorkerRejectionMessage(packageManifest, new NodeJobLimits(null, memoryMiB_Job, null, null));

            if (message is null)
            {
                Assert.Null(result);
            }
            else
            {
                Assert.Contains(message, result, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Verifies that a missing manifest or memory limit refuses, and that missing job limits mean those of the package.
        /// </summary>
        [Fact]
        public void NodeWorker_RejectionMessageMissingValues()
        {
            Assert.NotNull(Query.WorkerRejectionMessage(null, null));
            Assert.NotNull(Query.WorkerRejectionMessage(WorkerManifest(PackageKind.Task, null, null), null));
            Assert.Contains("tools", Query.WorkerRejectionMessage(new PackageManifest("digi.test", "1.0.0", PackageTrust.System, PackageKind.Step, 1, "net10.0", null, null, null, NodeSandboxMode.Lpac, "{}", null, null, null, null, new PackageLimits(60, 4096, null, 1), tools: ["digi.tool@1.0.0"]), null), StringComparison.Ordinal);
            Assert.Null(Query.WorkerRejectionMessage(WorkerManifest(PackageKind.Task, null, new PackageLimits(60, 4096, null, null)), null));
        }

        /// <summary>
        /// Verifies every way a job can end, and which rule wins when several hold.
        /// </summary>
        [Fact]
        public void NodeWorker_Outcome()
        {
            NodeWorkerMessage result = new() { NodeWorkerMessageType = NodeWorkerMessageType.Result, Json = "{\"sum\":3}" };
            NodeWorkerMessage error = new() { NodeWorkerMessageType = NodeWorkerMessageType.Error, ErrorType = "System.ArgumentException", Message = "Wrong input" };
            NodeWorkerMessage error_Memory = new() { NodeWorkerMessageType = NodeWorkerMessageType.Error, ErrorType = "System.OutOfMemoryException", IsOutOfMemory = true };

            // A finished result counts even after a stop, a time limit or a short memory.
            AssertOutcome(NodeOutboxKind.Complete, NodeJobReason.Undefined, new() { NodeWorkerMessage = result, ExitCode = 0 });
            AssertOutcome(NodeOutboxKind.Complete, NodeJobReason.Undefined, new() { NodeWorkerMessage = result, ExitCode = 0, IsStopRequested = true, IsTimedOut = true, IsMemoryLimitHit = true });
            Assert.Equal("{\"sum\":3}", Query.NodeWorkerOutcome(new() { NodeWorkerMessage = result, ExitCode = 0 }).ResultJson);

            // A result the worker did not end properly after is none.
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.Crash, new() { NodeWorkerMessage = result, ExitCode = 1 });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.Crash, new() { NodeWorkerMessage = result, ExitCode = null });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.Crash, new() { NodeWorkerMessage = result, ExitCode = 0, IsProtocolBroken = true });

            AssertOutcome(NodeOutboxKind.Canceled, NodeJobReason.Undefined, new() { NodeWorkerMessage = error_Memory, ExitCode = 1, IsStopRequested = true, IsTimedOut = true, IsMemoryLimitHit = true });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.Timeout, new() { NodeWorkerMessage = error_Memory, ExitCode = 1, IsTimedOut = true, IsMemoryLimitHit = true });

            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.MemoryLimit, new() { ExitCode = 0xC00000FD, IsMemoryLimitHit = true });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.MemoryLimit, new() { NodeWorkerMessage = error_Memory, ExitCode = 1 });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.MemoryLimit, new() { ExitCode = 0x8007000E });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.MemoryLimit, new() { ExitCode = 0xC0000017, IsProtocolBroken = true });

            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.Crash, new() { ExitCode = 0xC00000FD });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.Crash, new() { ExitCode = 0 });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.Crash, new() { NodeWorkerMessage = error, ExitCode = 1, IsProtocolBroken = true });
            AssertOutcome(NodeOutboxKind.Fail, NodeJobReason.Crash, null);
            Assert.Contains("0xC00000FD", Query.NodeWorkerOutcome(new() { ExitCode = 0xC00000FD }).Message, StringComparison.Ordinal);

            NodeWorkerOutcome nodeWorkerOutcome = Query.NodeWorkerOutcome(new() { NodeWorkerMessage = error, ExitCode = 1 });
            Assert.Equal((NodeOutboxKind.Fail, NodeJobReason.Undefined, "System.ArgumentException", "Wrong input"), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason, nodeWorkerOutcome.ErrorType, nodeWorkerOutcome.Message));
        }

        /// <summary>
        /// Verifies that what the job used is reported for every end that knows it.
        /// </summary>
        [Fact]
        public void NodeWorker_OutcomeMeasures()
        {
            NodeJobMeasures nodeJobMeasures = new(512, 10, 5, null, null, 4, 1480, null);
            NodeWorkerMessage result = new() { NodeWorkerMessageType = NodeWorkerMessageType.Result };

            Assert.All<NodeWorkerExit>(
                [
                    new() { NodeWorkerMessage = result, ExitCode = 0, NodeJobMeasures = nodeJobMeasures },
                    new() { IsStopRequested = true, NodeJobMeasures = nodeJobMeasures },
                    new() { IsMemoryLimitHit = true, NodeJobMeasures = nodeJobMeasures },
                    new() { ExitCode = 1, NodeJobMeasures = nodeJobMeasures },
                ],
                x => Assert.Equal(512, Query.NodeWorkerOutcome(x).Measures!.PeakMemoryMiB));
        }

        /// <summary>
        /// Verifies each reason for a benchmark on its own, both sides of the 30 days, and that nothing else is a reason (D60).
        /// </summary>
        [Fact]
        public void NodeBenchmark_IsDue()
        {
            DateTimeOffset now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
            NodeSpecification nodeSpecification = BenchmarkComputer("Ryzen", 32, 65536);

            Assert.False(due(state(now), nodeSpecification));
            Assert.True(due(null, nodeSpecification));
            Assert.True(due(new NodeBenchmarkState(null, "Ryzen", 32, 65536, 75), nodeSpecification));
            Assert.True(due(state(null), nodeSpecification));

            Assert.True(due(state(now), BenchmarkComputer("Other", 32, 65536)));
            Assert.True(due(state(now), BenchmarkComputer("Ryzen", 16, 65536)));
            Assert.True(due(state(now), BenchmarkComputer("Ryzen", 32, 32768)));
            Assert.True(Query.IsBenchmarkDue(state(now), nodeSpecification, 50, 1, now));
            Assert.True(Query.IsBenchmarkDue(state(now), nodeSpecification, 75, 2, now));

            Assert.False(due(state(now.AddDays(-30).AddTicks(1)), nodeSpecification));
            Assert.True(due(state(now.AddDays(-30)), nodeSpecification));
            Assert.False(due(state(now.AddHours(1)), nodeSpecification));
            Assert.True(due(state(now.AddDays(2)), nodeSpecification));

            // An unknown computer is not measured: every later reading would look like a change.
            Assert.False(due(null, null));
            Assert.False(due(state(now), new NodeSpecification(null, 65536, null, null, null, null, null, null, null, null)));

            bool due(NodeBenchmarkState? nodeBenchmarkState, NodeSpecification? nodeSpecification_Now) => Query.IsBenchmarkDue(nodeBenchmarkState, nodeSpecification_Now, 75, 1, now);
            static NodeBenchmarkState state(DateTimeOffset? measuredAt) => new(new BenchmarkSpecification(1480, 31200, 24, 1, measuredAt), "Ryzen", 32, 65536, 75);
        }

        /// <summary>
        /// Verifies that each condition holds the benchmark back, and that Measure again skips only the check of other programs.
        /// </summary>
        /// <param name="hasJob">Whether a job is held or can be claimed.</param>
        /// <param name="canClaim">Whether jobs may run now.</param>
        /// <param name="hasTurn">Whether this Windows profile has the turn.</param>
        /// <param name="onBattery">Whether the computer runs on battery.</param>
        /// <param name="otherCpuPercent">The processor share of other programs.</param>
        /// <param name="expected">The expected answer without a request.</param>
        /// <param name="expected_Requested">The expected answer after Measure again.</param>
        [Theory]
        [InlineData(false, true, true, false, 20, true, true)]
        [InlineData(false, true, true, null, 0, true, true)]
        [InlineData(false, true, true, false, 21, false, true)]
        [InlineData(false, true, true, false, null, false, true)]
        [InlineData(true, true, true, false, 0, false, false)]
        [InlineData(false, false, true, false, 0, false, false)]
        [InlineData(false, true, false, false, 0, false, false)]
        [InlineData(false, true, true, true, 0, false, false)]
        public void NodeBenchmark_IsAllowed(bool hasJob, bool canClaim, bool hasTurn, bool? onBattery, int? otherCpuPercent, bool expected, bool expected_Requested)
        {
            Assert.Equal(expected, Query.IsBenchmarkAllowed(hasJob, canClaim, hasTurn, onBattery, otherCpuPercent, false));
            Assert.Equal(expected_Requested, Query.IsBenchmarkAllowed(hasJob, canClaim, hasTurn, onBattery, otherCpuPercent, true));
        }

        /// <summary>
        /// Verifies that the last benchmark survives a round trip and a copy.
        /// </summary>
        [Fact]
        public void NodeBenchmark_State()
        {
            NodeBenchmarkState nodeBenchmarkState = new(new BenchmarkSpecification(1480, 31200, 24, 1, new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero)), "Ryzen", 32, 65536, 75);
            Core.xUnit.Query.SerializationCheck(nodeBenchmarkState);

            NodeBenchmarkState nodeBenchmarkState_Copy = new(nodeBenchmarkState);
            Assert.Equal(("Ryzen", 32, 65536, 75), (nodeBenchmarkState_Copy.CpuModel, nodeBenchmarkState_Copy.LogicalProcessors, nodeBenchmarkState_Copy.MemoryMiB, nodeBenchmarkState_Copy.MaxCpuPercent));
            Assert.Equal(31200, nodeBenchmarkState_Copy.BenchmarkSpecification!.MultiThread);
            Assert.Equal(nodeBenchmarkState.BenchmarkSpecification!.MeasuredAt, nodeBenchmarkState_Copy.BenchmarkSpecification.MeasuredAt);
        }

        private static void AssertOutcome(NodeOutboxKind nodeOutboxKind, NodeJobReason nodeJobReason, NodeWorkerExit? nodeWorkerExit)
        {
            NodeWorkerOutcome nodeWorkerOutcome = Query.NodeWorkerOutcome(nodeWorkerExit);
            Assert.Equal((nodeOutboxKind, nodeJobReason), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason));
        }

        private static NodeSpecification BenchmarkComputer(string model, int logicalProcessors, int memoryMiB)
        {
            return new NodeSpecification(new CpuSpecification(model, null, logicalProcessors, null), memoryMiB, null, null, null, null, null, null, null, null);
        }

        private static PackageManifest WorkerManifest(PackageKind packageKind, string? capability, PackageLimits? packageLimits)
        {
            return new PackageManifest(
                "digi.test",
                "1.0.0",
                PackageTrust.System,
                packageKind,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("a.dll", "A.Task"),
                capability is null ? null : [capability],
                NodeSandboxMode.AppContainer,
                "{}",
                [new PackageFile("lib/a.dll", new string('0', 64), 1)],
                new PackageExecution(true, true, 5, false),
                null,
                new PackageResources(1, 0, 1),
                packageLimits);
        }
    }
}
