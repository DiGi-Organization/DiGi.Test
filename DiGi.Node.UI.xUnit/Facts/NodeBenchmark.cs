using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The kernel gives its right result in a real sandbox on one and on all granted threads, stays within the granted threads, and leaves nothing behind.
        /// </summary>
        [MediumFact]
        public async Task NodeBenchmark_MeasuresInTheSandbox()
        {
            using SandboxHarness sandboxHarness = new();

            BenchmarkSpecification? benchmarkSpecification = await Canary(sandboxHarness).MeasureAsync(CanaryPath(sandboxHarness), 4, 100);

            Assert.NotNull(benchmarkSpecification);
            Assert.True(benchmarkSpecification.SingleThread > 0);
            Assert.True(benchmarkSpecification.MultiThread > benchmarkSpecification.SingleThread);
            Assert.Equal((4, 1, null), (benchmarkSpecification.Threads, benchmarkSpecification.Version, benchmarkSpecification.MeasuredAt));
            Assert.Empty(DiGi.Node.UI.Query.SandboxProfileNames(sandboxHarness.ProfilePrefix));
            Assert.False(Directory.Exists(Path.Combine(sandboxHarness.DirectoryPath, "data", "canary")));
        }

        /// <summary>
        /// A cancelled measurement ends at once and its processors are free by then: a job that needs every one of them starts. A package that gives no score gives none.
        /// </summary>
        [MediumFact]
        public async Task NodeBenchmark_MakesWay()
        {
            using SandboxHarness sandboxHarness = new();
            using CancellationTokenSource cancellationTokenSource = new();
            TaskCompletionSource taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<BenchmarkSpecification?> task = Canary(sandboxHarness, x =>
            {
                WindowsNodeWorker? result = sandboxHarness.Launcher.Start(x);
                taskCompletionSource.SetResult();
                return result;
            }).MeasureAsync(CanaryPath(sandboxHarness), Environment.ProcessorCount, 3000, cancellationTokenSource.Token);

            await taskCompletionSource.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(300);
            Assert.Null(sandboxHarness.Launcher.Start(sandboxHarness.Job("sum", NodeSandboxMode.Lpac, 1)));

            Stopwatch stopwatch = Stopwatch.StartNew();
            await cancellationTokenSource.CancelAsync();
            Assert.Null(await task);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), stopwatch.Elapsed.ToString());
            using WindowsNodeWorker? windowsNodeWorker = sandboxHarness.Launcher.Start(sandboxHarness.Job("sum", NodeSandboxMode.Lpac, 1));
            Assert.NotNull(windowsNodeWorker);
            await EndAsync(windowsNodeWorker);

            Assert.Null(await Canary(sandboxHarness).MeasureAsync(sandboxHarness.PackagePath, 1));
        }

        /// <summary>
        /// The tray measures once the computer was quiet for 10 seconds, on the threads of the budget and with the turn; it keeps the score for the next start, sends it with the computer, gives it to the jobs and does not measure again.
        /// </summary>
        [MediumFact]
        public async Task NodeBenchmark_RunsWhenQuiet()
        {
            await using NodeJobHarness nodeJobHarness = Computer(new NodeJobHarness());
            nodeJobHarness.Host.Measure = Scores;
            int activities = 0;
            nodeJobHarness.Manager.ActivityChanged += (_, _) => Interlocked.Increment(ref activities);

            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(9);
            Assert.Empty(nodeJobHarness.Host.Measurements);

            // Another program starts the wait again.
            nodeJobHarness.Machine.Cpu = 21;
            await nodeJobHarness.AdvanceAsync(1);
            nodeJobHarness.Machine.Cpu = 20;
            await nodeJobHarness.AdvanceAsync(10);
            Assert.Empty(nodeJobHarness.Host.Measurements);

            int activities_Before = Volatile.Read(ref activities);
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Equal([16], nodeJobHarness.Host.Measurements);
            Assert.True(Volatile.Read(ref activities) > activities_Before);
            Assert.False(nodeJobHarness.RunTurn.IsHeld);
            Assert.False(nodeJobHarness.Manager.IsMeasuring);

            BenchmarkSpecification benchmarkSpecification = nodeJobHarness.Manager.WithBenchmark(nodeJobHarness.Machine.Specification())!.Benchmark!;
            Assert.Equal((4000, 60000, 16), (benchmarkSpecification.SingleThread, benchmarkSpecification.MultiThread, benchmarkSpecification.Threads));
            Assert.NotNull(benchmarkSpecification.MeasuredAt);

            await nodeJobHarness.RunJobAsync();
            Assert.Equal(4000, nodeJobHarness.Host.SpeedSingle);

            // After a start of the tray the score is there; another processor has none.
            nodeJobHarness.Restart();
            Computer(nodeJobHarness);
            Assert.Equal(60000, nodeJobHarness.Manager.WithBenchmark(nodeJobHarness.Machine.Specification())!.Benchmark?.MultiThread);
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(12);
            Assert.Single(nodeJobHarness.Host.Measurements);
            nodeJobHarness.Machine.LogicalProcessors = 64;
            Assert.Null(nodeJobHarness.Manager.WithBenchmark(nodeJobHarness.Machine.Specification())!.Benchmark);
        }

        /// <summary>
        /// Each condition holds the measurement back on its own, also when the user asked for it.
        /// </summary>
        [MediumFact]
        public async Task NodeBenchmark_Waits()
        {
            (string Name, Action<NodeJobHarness> Action)[] cases =
            [
                ("sandbox failed", x => x.Host.SandboxOk = false),
                ("paused", x => x.Settings = new() { Paused = true }),
                ("user active", x => { x.Settings = new() { OnlyWhenIdle = true }; x.Machine.Idle = TimeSpan.FromMinutes(1); }),
                ("on battery", x => { x.Settings = new() { RunOnBattery = true }; x.Machine.OnBattery = true; }),
                ("no run turn", x => x.RunTurn.CanTake = false),
                ("unknown computer", x => x.Manager.WithBenchmark(null)),
            ];

            foreach ((string name, Action<NodeJobHarness> action) in cases)
            {
                await using NodeJobHarness nodeJobHarness = Computer(new NodeJobHarness());
                nodeJobHarness.Host.Measure = Scores;
                action(nodeJobHarness);
                nodeJobHarness.Manager.RequestBenchmark();

                await nodeJobHarness.TickAsync();
                await nodeJobHarness.AdvanceAsync(12);

                Assert.True(nodeJobHarness.Host.Measurements.Count == 0, name);
                Assert.False(nodeJobHarness.Manager.IsWaitingForTurn, name);
            }
        }

        /// <summary>
        /// Measure again does not wait for other programs and measures although no measurement is due, once.
        /// </summary>
        [MediumFact]
        public async Task NodeBenchmark_MeasuresAgain()
        {
            await using NodeJobHarness nodeJobHarness = Computer(new NodeJobHarness());
            nodeJobHarness.Host.Measure = Scores;
            nodeJobHarness.Machine.Cpu = 90;

            for (int i = 1; i <= 2; i++)
            {
                nodeJobHarness.Manager.RequestBenchmark();
                await nodeJobHarness.TickAsync();
                await nodeJobHarness.AdvanceAsync(3);
                Assert.Equal(i, nodeJobHarness.Host.Measurements.Count);
            }
        }

        /// <summary>
        /// A waiting job ends the running measurement and is claimed; the measurement comes back after the job. The end of the tray ends it too.
        /// </summary>
        [MediumFact]
        public async Task NodeBenchmark_GivesWayToAJob()
        {
            await using NodeJobHarness nodeJobHarness = Computer(new NodeJobHarness());
            nodeJobHarness.Manager.RequestBenchmark();
            await nodeJobHarness.TickAsync();
            Assert.True(nodeJobHarness.Manager.IsMeasuring);
            Assert.True(nodeJobHarness.RunTurn.IsHeld);

            // The turn stays while it runs, although no job needs it.
            await nodeJobHarness.AdvanceAsync(3);
            Assert.True(nodeJobHarness.RunTurn.IsHeld);

            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            Assert.False(nodeJobHarness.Manager.IsMeasuring);
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Single(nodeJobHarness.Host.Measurements);

            fakeNodeWorker.Complete();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Manager.IsMeasuring);
            Assert.Equal(2, nodeJobHarness.Host.Measurements.Count);

            await nodeJobHarness.Manager.ShutdownAsync(NodeJobReason.Shutdown).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(nodeJobHarness.Manager.IsMeasuring);
            Assert.False(File.Exists(Path.Combine(nodeJobHarness.DirectoryPath, FileName.Benchmark)));
        }

        /// <summary>
        /// A measurement without a score is tried again after an hour, one that throws too, and a damaged file means a new measurement.
        /// </summary>
        [MediumFact]
        public async Task NodeBenchmark_TriesAgainAfterAFailure()
        {
            await using NodeJobHarness nodeJobHarness = Computer(new NodeJobHarness());
            File.WriteAllText(Path.Combine(nodeJobHarness.DirectoryPath, FileName.Benchmark), "[");
            nodeJobHarness.Host.Measure = () => null;
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(30);
            Assert.Single(nodeJobHarness.Host.Measurements);

            nodeJobHarness.Host.Measure = () => throw new InvalidOperationException("Windows refused.");
            nodeJobHarness.Clock.Advance(Timing.BenchmarkRetry);
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(30);
            Assert.Equal(2, nodeJobHarness.Host.Measurements.Count);

            nodeJobHarness.Host.Measure = Scores;
            nodeJobHarness.Clock.Advance(Timing.BenchmarkRetry);
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(12);
            Assert.Equal(3, nodeJobHarness.Host.Measurements.Count);
            Assert.Equal(4000, Create.NodeBenchmarkState(Path.Combine(nodeJobHarness.DirectoryPath, FileName.Benchmark))?.BenchmarkSpecification?.SingleThread);
        }

        /// <summary>
        /// Against the real routes: the server knows the score as soon as the measurement ended, without another reading of the computer.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeBenchmark_ReachesTheServer()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;

            await using NodeServerTray nodeServerTray = NodeServerTray.Start(nodeServerFixture);
            nodeServerTray.FakeNodeWorkerHost.Measure = Scores;
            nodeServerTray.NodeJobManager.ActivityChanged += (_, _) => nodeServerTray.NodeHeartbeatLoop.Signal();
            nodeServerTray.NodeJobManager.RequestBenchmark();

            await UntilJobValueAsync(nodeServerFixture, $"SELECT (specification->'Benchmark'->>'MultiThread')::int FROM node.node WHERE id = '{nodeId}'", 60000);
            Assert.Equal([24], nodeServerTray.FakeNodeWorkerHost.Measurements);
        }

        private static BenchmarkSpecification Scores()
        {
            return new BenchmarkSpecification(4000, 60000, 16, Benchmark.Version, null);
        }

        // What the first heartbeat brings: the budget and the computer.
        private static NodeJobHarness Computer(NodeJobHarness nodeJobHarness)
        {
            nodeJobHarness.Offer(false);
            nodeJobHarness.Manager.WithBenchmark(nodeJobHarness.Machine.Specification());
            return nodeJobHarness;
        }
    }
}
