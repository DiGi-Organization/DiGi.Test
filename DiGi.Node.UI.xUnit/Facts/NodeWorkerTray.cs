using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Runtime.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // The self-contained program; it is missing until the script ran, and then the fact fails instead of passing without it.
        private static string PublishedPath
        {
            get
            {
                string result = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Node.UI", "publish"));
                Assert.True(File.Exists(Path.Combine(result, FileName.Worker)), "The published worker is missing. Run DiGi.Maintenance/Scripts/PublishNode.ps1 first.");
                return result;
            }
        }

        /// <summary>
        /// The published worker starts in both sandboxes and runs on the .NET it brought along, not on the installed one.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerTray_PublishedWorkerBringsItsRuntime()
        {
            using SandboxHarness sandboxHarness = new(PublishedPath);
            foreach (NodeSandboxMode nodeSandboxMode in new[] { NodeSandboxMode.Lpac, NodeSandboxMode.AppContainer })
            {
                using WindowsNodeWorker windowsNodeWorker = sandboxHarness.Start("runtime", nodeSandboxMode);
                Assert.Equal(nodeSandboxMode, windowsNodeWorker.NodeSandboxMode);

                NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);
                Assert.True(nodeWorkerOutcome.Kind == NodeOutboxKind.Complete, nodeWorkerOutcome.Message + windowsNodeWorker.ErrorText);
                string directory = (string)JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!["directory"]!;
                Assert.Equal(Path.Combine(sandboxHarness.DirectoryPath, "app"), Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), ignoreCase: true);
            }

            sandboxHarness.AssertNothingLeft();
        }

        /// <summary>
        /// The host exactly as the tray creates it, on the published program: it knows its worker, passes the self-check and measures the speed. In a folder without a worker it fails the check instead of throwing.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeWorkerTray_HostOfThePublishedTray()
        {
            using SandboxHarness sandboxHarness = new(PublishedPath);
            string dataDirectory = Directory.CreateDirectory(Path.Combine(sandboxHarness.DirectoryPath, "data")).FullName;
            using HttpClientScope httpClientScope = new();
            using NodeSession nodeSession = new(new MemoryNodeKeyStore(), httpClientScope.NodeWebAPIClient, Path.Combine(dataDirectory, FileName.Identity));

            using (WindowsNodeWorkerHost windowsNodeWorkerHost_Empty = DiGi.Node.UI.Create.WindowsNodeWorkerHost(dataDirectory, dataDirectory, nodeSession, () => new NodeSettingOptions()))
            {
                Assert.Null(windowsNodeWorkerHost_Empty.WorkerVersion);
                await windowsNodeWorkerHost_Empty.CheckSandboxAsync();
                Assert.False(windowsNodeWorkerHost_Empty.SandboxOk);
            }

            using WindowsNodeWorkerHost windowsNodeWorkerHost = DiGi.Node.UI.Create.WindowsNodeWorkerHost(dataDirectory, Path.Combine(sandboxHarness.DirectoryPath, "app"), nodeSession, () => new NodeSettingOptions());
            Assert.StartsWith("0.", windowsNodeWorkerHost.WorkerVersion, StringComparison.Ordinal);
            windowsNodeWorkerHost.Sweep();
            Assert.Null(windowsNodeWorkerHost.SandboxOk);

            await windowsNodeWorkerHost.CheckSandboxAsync().WaitAsync(TimeSpan.FromSeconds(25));
            Assert.NotEqual(false, windowsNodeWorkerHost.SandboxOk);
            Skip.If(windowsNodeWorkerHost.SandboxOk is null, "The self-check needs the network.");

            BenchmarkSpecification? benchmarkSpecification = await windowsNodeWorkerHost.MeasureAsync(2).WaitAsync(TimeSpan.FromSeconds(25));
            Assert.Equal(2, benchmarkSpecification?.Threads);
        }

        /// <summary>
        /// What a job says before its supervisor listens is told once it does, and the signed manifest decides whether it may run on battery.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerTray_EarlyLinesAreKept()
        {
            using SandboxHarness sandboxHarness = new();
            NodeWorkerStart nodeWorkerStart = sandboxHarness.Job("early", NodeSandboxMode.Lpac, 1);
            JsonObject jsonObject = nodeWorkerStart.PackageManifest!.ToJsonObject()!;
            jsonObject["Requirements"] = new PackageRequirements(new MachineRequirement(null, null, null, null, null, null, null, false), null).ToJsonObject();

            using WindowsNodeWorker windowsNodeWorker = sandboxHarness.Launcher.Start(new NodeWorkerStart() { JobId = nodeWorkerStart.JobId, JobDirectory = nodeWorkerStart.JobDirectory, PackageManifest = new PackageManifest(jsonObject), Paths = nodeWorkerStart.Paths, InputJson = nodeWorkerStart.InputJson, MemoryMiB = nodeWorkerStart.MemoryMiB, Threads = nodeWorkerStart.Threads })!;
            Assert.False(windowsNodeWorker.AllowOnBattery);

            await Task.Delay(900);
            List<NodeWorkerReport> nodeWorkerReports = Reports(windowsNodeWorker);
            Assert.Equal(NodeOutboxKind.Complete, (await EndAsync(windowsNodeWorker)).Kind);
            Assert.Contains(nodeWorkerReports, x => x.LogLines?.Exists(y => y.Contains("Before anybody listens", StringComparison.Ordinal)) == true);

            using WindowsNodeWorker windowsNodeWorker_Default = sandboxHarness.Start("sum", values: ("values", new JsonArray(1, 2)));
            Assert.True(windowsNodeWorker_Default.AllowOnBattery);
            await EndAsync(windowsNodeWorker_Default);
        }

        /// <summary>
        /// The sandbox is the first line of the log, at the server and in the local copy, and is shown with the job. The local copy goes with the job.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerTray_LogStartsWithTheSandbox()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.Configure = x => x.NodeSandboxMode = NodeSandboxMode.Lpac;
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            string path = Path.Combine(nodeJobHarness.DirectoryPath, DirectoryName.Jobs, fakeNodeJob.Id.ToString("D"), FileName.JobLog);

            fakeNodeWorker.Report(1, 2, logLines: ["first", "second\r\nline"]);
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.LogLines.Count == 3, seconds: 30);

            Assert.Equal(["Sandbox: LPAC", "first"], fakeNodeJob.LogLines.Take(2));
            Assert.Equal(["Sandbox: LPAC", "first", "second line"], File.ReadAllLines(path).Select(x => x[(x.IndexOf('Z') + 2)..]));
            Assert.Equal(NodeSandboxMode.Lpac, Assert.Single(nodeJobHarness.Manager.Jobs()).NodeSandboxMode);

            fakeNodeWorker.Complete();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded && !File.Exists(path));
        }

        /// <summary>
        /// The local log stops at its limit, and a folder that is gone is no exception.
        /// </summary>
        [Fact]
        public void NodeWorkerTray_LocalLogIsLimited()
        {
            string directory = NewNodeDirectory();
            string path = Path.Combine(directory, FileName.JobLog);
            using (FileStream fileStream = File.Create(path))
            {
                fileStream.SetLength(10 * 1024 * 1024);
            }

            Assert.True(DiGi.Node.UI.Modify.TryAppendJobLog(path, ["more"], DateTimeOffset.UnixEpoch));
            Assert.Equal(10 * 1024 * 1024, new FileInfo(path).Length);

            File.Delete(path);
            Assert.True(DiGi.Node.UI.Modify.TryAppendJobLog(path, ["Łódź"], DateTimeOffset.UnixEpoch));
            Assert.Equal("1970-01-01T00:00:00Z Łódź", Assert.Single(File.ReadAllLines(path)));

            Directory.Delete(directory, true);
            Assert.False(DiGi.Node.UI.Modify.TryAppendJobLog(path, ["more"], DateTimeOffset.UnixEpoch));
        }

        /// <summary>
        /// Offline, a job says how long it goes on: the lease and the resume limit after the last renewal, or the resume limit after it was given up for sleep. The time goes down and is gone once the connection is back.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerTray_OfflineJobCountsDown()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync(x => x.ResumeLimitSeconds = 600);
            fakeNodeWorker.Report(35, 100);
            await nodeJobHarness.AdvanceAsync(25);
            Assert.Null(Assert.Single(nodeJobHarness.Manager.Jobs()).TimeLeft);

            nodeJobHarness.Server.Offline = true;
            await nodeJobHarness.AdvanceAsync(60);
            TimeSpan timeLeft = Assert.Single(nodeJobHarness.Manager.Jobs()).TimeLeft!.Value;
            Assert.InRange(timeLeft, TimeSpan.FromSeconds(720 - 60 - 21), TimeSpan.FromSeconds(720 - 60));

            await nodeJobHarness.AdvanceAsync(60);
            NodeJobInfo nodeJobInfo = Assert.Single(nodeJobHarness.Manager.Jobs());
            Assert.InRange(nodeJobInfo.TimeLeft!.Value, timeLeft - TimeSpan.FromSeconds(62), timeLeft - TimeSpan.FromSeconds(58));
            Assert.Matches(@"^Offline — the job continues and reports when the connection is back \((9|10) min left\)\.$", nodeJobInfo.StatusText);
            Assert.Matches(@" 35 / 100 \(35 %\) \(offline, (9|10) min left\)$", DiGi.Node.UI.Query.JobText(nodeJobInfo));

            nodeJobHarness.Server.Offline = false;
            nodeJobHarness.Manager.Wake();
            await nodeJobHarness.UntilAsync(() => !Assert.Single(nodeJobHarness.Manager.Jobs()).IsOffline, seconds: 30);
            Assert.Null(Assert.Single(nodeJobHarness.Manager.Jobs()).TimeLeft);

            // Given up for sleep: from then on the server waits only for the resume limit.
            await nodeJobHarness.Manager.SuspendAsync();
            Assert.InRange(Assert.Single(nodeJobHarness.Manager.Jobs()).TimeLeft!.Value, TimeSpan.FromSeconds(595), TimeSpan.FromSeconds(600));
        }

        /// <summary>
        /// The texts of the time left and of the sandbox.
        /// </summary>
        [Fact]
        public void NodeWorkerTray_Texts()
        {
            Assert.Null(DiGi.Node.UI.Query.TimeLeftText(null));
            Assert.Equal("less than a minute left", DiGi.Node.UI.Query.TimeLeftText(TimeSpan.Zero));
            Assert.Equal("1 min left", DiGi.Node.UI.Query.TimeLeftText(TimeSpan.FromSeconds(119)));
            Assert.Equal("1 h 0 min left", DiGi.Node.UI.Query.TimeLeftText(TimeSpan.FromHours(1)));
            Assert.Equal("24 h 2 min left", DiGi.Node.UI.Query.TimeLeftText(TimeSpan.FromSeconds(86520)));

            Assert.Null(DiGi.Node.UI.Query.SandboxText(NodeSandboxMode.Undefined));
            Assert.Equal("Sandbox: AppContainer", DiGi.Node.UI.Query.SandboxText(NodeSandboxMode.AppContainer));
        }

        /// <summary>
        /// With RunOnBattery on, a job whose package forbids battery is interrupted at the line and waits for mains power, while the other job goes on.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerTray_PackageForbidsBattery()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Settings = new() { RunOnBattery = true };
            FakeNodeJob fakeNodeJob_Mains = nodeJobHarness.Server.Offer();
            FakeNodeJob fakeNodeJob_Any = nodeJobHarness.Server.Offer();
            nodeJobHarness.Host.Configure = x => x.AllowOnBattery = x.JobId != fakeNodeJob_Mains.Id;
            List<FakeNodeWorker> fakeNodeWorkers = await nodeJobHarness.RunJobsAsync(fakeNodeJob_Mains, fakeNodeJob_Any);

            nodeJobHarness.Machine.OnBattery = true;
            nodeJobHarness.Machine.Battery = 31;
            await nodeJobHarness.AdvanceAsync(10);
            Assert.Empty(nodeJobHarness.Server.Of("abandon"));

            nodeJobHarness.Machine.Battery = 30;
            await nodeJobHarness.UntilAsync(() => fakeNodeWorkers[0].IsKilled, seconds: 5);
            Assert.Equal(NodeJobReason.OnBattery, new NodeJobAbandonRequest(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body).Reason);

            // Not taken back on battery, although the setting would let it run.
            await nodeJobHarness.AdvanceAsync(10);
            Assert.Empty(nodeJobHarness.Server.Of("resume"));
            Assert.False(fakeNodeWorkers[1].IsKilled);

            nodeJobHarness.Machine.OnBattery = false;
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Workers.Count == 3);
            Assert.Equal(fakeNodeJob_Mains.Id, nodeJobHarness.Host.Workers[2].JobId);
        }

        /// <summary>
        /// The package cache is tidied at the start and once a day.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerTray_CacheIsTidiedDaily()
        {
            await using NodeJobHarness nodeJobHarness = new();
            await nodeJobHarness.AdvanceAsync(5);
            Assert.Equal(1, nodeJobHarness.Host.Sweeps);

            nodeJobHarness.Clock.Advance(TimeSpan.FromHours(25));
            await nodeJobHarness.AdvanceAsync(2);
            Assert.Equal(2, nodeJobHarness.Host.Sweeps);
        }

        /// <summary>
        /// The window shows the measured speed and offers to measure it, only on a computer that may run jobs, and says that it waits or measures.
        /// </summary>
        [Fact]
        public void NodeWorkerTray_WindowMeasuresTheSpeed()
        {
            RunSta(() =>
            {
                MainWindow mainWindow = new();
                mainWindow.SetData(new NodeSettingOptions(), null, true);
                mainWindow.SetSessionState(NodeSessionState.Connected);
                NodeSpecification nodeSpecification = new FakeNodeMachine().Specification()!;
                mainWindow.SetSpecification(nodeSpecification);
                Button button = Named<Button>(mainWindow, "Button_Measure");

                foreach (bool? sandboxOk in new bool?[] { null, false })
                {
                    mainWindow.SetWorkerHost(true, sandboxOk);
                    Assert.Equal(Visibility.Collapsed, button.Visibility);
                }

                mainWindow.SetWorkerHost(true, true);
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.Equal("Meas_ure the speed", button.Content);

                int requests = 0;
                mainWindow.MeasureRequested += (s, e) => requests++;
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(1, requests);

                mainWindow.SetMeasuring(false, true);
                Assert.Equal(("Waiting to measure the speed\u2026", false), (button.Content, button.IsEnabled));
                mainWindow.SetMeasuring(true, true);
                Assert.Equal(("Measuring the speed\u2026", false), (button.Content, button.IsEnabled));

                mainWindow.SetMeasuring(false, false);
                mainWindow.SetSpecification(new NodeSpecification(nodeSpecification.Cpu, null, null, null, null, null, null, null, null, new BenchmarkSpecification(3700, 31200, 24, 1, DateTimeOffset.UtcNow)));
                Assert.Equal(("Meas_ure again", true), (button.Content, button.IsEnabled));
                Assert.Equal("Fact processor \u00b7 16C/32T \u00b7 speed 31,200", ShownText(mainWindow, "TextBlock_Specification"));

                mainWindow.Close();
                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// Asking for a measurement shows at once, and it is over when the score is there.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerTray_RequestedMeasurementShows()
        {
            await using NodeJobHarness nodeJobHarness = Computer(new NodeJobHarness());
            int changes = 0;
            nodeJobHarness.Manager.Changed += (s, e) => changes++;

            nodeJobHarness.Manager.RequestBenchmark();
            Assert.True(nodeJobHarness.Manager.IsBenchmarkRequested);
            Assert.True(changes > 0);

            nodeJobHarness.Host.Measure = () => new BenchmarkSpecification(3700, 31200, 16, Benchmark.Version, null);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Measurements.Count == 1 && !nodeJobHarness.Manager.IsBenchmarkRequested, seconds: 30);
            Assert.Equal(31200, nodeJobHarness.Manager.WithBenchmark(nodeJobHarness.Machine.Specification())?.Benchmark?.MultiThread);
        }

        // A client that reaches nothing.
        private sealed class HttpClientScope : IDisposable
        {
            private readonly System.Net.Http.HttpClient httpClient = new() { BaseAddress = new Uri("http://127.0.0.1:9/") };

            public HttpClientScope()
            {
                NodeWebAPIClient = new NodeWebAPIClient(httpClient, "0.1.0");
            }

            public NodeWebAPIClient NodeWebAPIClient { get; }

            public void Dispose()
            {
                httpClient.Dispose();
            }
        }
    }
}
