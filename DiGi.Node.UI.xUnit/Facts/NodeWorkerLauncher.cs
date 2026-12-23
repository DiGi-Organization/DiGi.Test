using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the real worker runs a task in both sandboxes, that what the package prints does not reach the protocol, and that nothing stays behind.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Completes()
        {
            foreach (NodeSandboxMode nodeSandboxMode in new NodeSandboxMode[] { NodeSandboxMode.AppContainer, NodeSandboxMode.Lpac })
            {
                using SandboxHarness sandboxHarness = new();
                WindowsNodeWorker windowsNodeWorker = sandboxHarness.Start("sum", nodeSandboxMode, values: [("values", new JsonArray(1, 2))]);
                List<NodeWorkerReport> nodeWorkerReports = Reports(windowsNodeWorker);

                NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);

                Assert.True(nodeWorkerOutcome.Kind == NodeOutboxKind.Complete, string.Concat(nodeWorkerOutcome.ErrorType, " ", nodeWorkerOutcome.Message, " ", windowsNodeWorker.ErrorText));
                JsonNode jsonNode = JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!;
                Assert.Equal((true, 3, string.Empty, "0.5"), ((bool)jsonNode["ok"]!, (int)jsonNode["sum"]!, (string?)jsonNode["culture"], (string?)jsonNode["half"]));
                Assert.Contains("not a line of the protocol", windowsNodeWorker.ErrorText, StringComparison.Ordinal);
                Assert.Contains(nodeWorkerReports, x => x.LogLines?.Contains("Warning: Adding 2 numbers in Łódź") == true);
                Assert.Contains(nodeWorkerReports, x => x.Current == 0 && x.Total is null);
                Assert.InRange(nodeWorkerOutcome.Measures!.PeakMemoryMiB!.Value, 1, 512);
                Assert.True(nodeWorkerOutcome.Measures.RunSeconds > 0);
                Assert.Equal(2, nodeWorkerOutcome.Measures.GrantedThreads);
                sandboxHarness.AssertNothingLeft();
            }
        }

        /// <summary>
        /// Verifies what the job can reach: its own folder and nothing else, and that the denied places can be reached without a sandbox.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Folders()
        {
            foreach (NodeSandboxMode nodeSandboxMode in new NodeSandboxMode[] { NodeSandboxMode.AppContainer, NodeSandboxMode.Lpac })
            {
                using SandboxHarness sandboxHarness = new();
                string path_Secret = Path.Combine(sandboxHarness.DirectoryPath, "secret.txt");
                File.WriteAllText(path_Secret, "secret");
                Assert.Equal("secret", File.ReadAllText(path_Secret));
                WindowsNodeWorker windowsNodeWorker = sandboxHarness.Start("files", nodeSandboxMode, values: [("secret", path_Secret), ("cache", sandboxHarness.PackagePath)]);

                NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);

                Assert.True(nodeWorkerOutcome.Kind == NodeOutboxKind.Complete, string.Concat(nodeWorkerOutcome.ErrorType, " ", nodeWorkerOutcome.Message));
                JsonNode jsonNode = JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!;
                Assert.Equal(nameof(UnauthorizedAccessException), (string?)jsonNode["above"]);
                Assert.Equal(nameof(UnauthorizedAccessException), (string?)jsonNode["secret"]);
                Assert.Equal(nameof(UnauthorizedAccessException), (string?)jsonNode["cache"]);
                Assert.Equal("Win32Exception", (string?)jsonNode["child"]);
                Assert.Null((string?)jsonNode["user"]);
                Assert.StartsWith((string)jsonNode["scratch"]!, (string)jsonNode["temp"]!, StringComparison.OrdinalIgnoreCase);
                Assert.StartsWith(sandboxHarness.DirectoryPath, (string)jsonNode["scratch"]!, StringComparison.OrdinalIgnoreCase);
                sandboxHarness.AssertNothingLeft();
            }
        }

        /// <summary>
        /// Verifies that a step reads its own inputs and cannot change them, and that the inputs of a job that runs at the same time stay closed to it.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Inputs()
        {
            foreach (NodeSandboxMode nodeSandboxMode in new NodeSandboxMode[] { NodeSandboxMode.AppContainer, NodeSandboxMode.Lpac })
            {
                using SandboxHarness sandboxHarness = new();
                string path_Other = write(Path.Combine(sandboxHarness.DirectoryPath, "jobs", "other"));
                using WindowsNodeWorker windowsNodeWorker_Other = start("stubborn", path_Other, null);

                NodeWorkerStart nodeWorkerStart = sandboxHarness.Job("inputs", nodeSandboxMode, 1);
                string path = write(nodeWorkerStart.JobDirectory!);
                using WindowsNodeWorker windowsNodeWorker = start("inputs", path, path_Other);
                NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);
                windowsNodeWorker_Other.Kill();
                await EndAsync(windowsNodeWorker_Other);

                Assert.True(nodeWorkerOutcome.Kind == NodeOutboxKind.Complete, string.Concat(nodeWorkerOutcome.ErrorType, " ", nodeWorkerOutcome.Message));
                JsonNode jsonNode = JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!;
                Assert.Equal("allowed", (string?)jsonNode["own"]);
                foreach (string name in new string[] { "other", "write", "new", "delete" })
                {
                    Assert.Equal((name, nameof(UnauthorizedAccessException)), (name, (string?)jsonNode[name]));
                }

                WindowsNodeWorker start(string action, string path_Own, string? path_Foreign)
                {
                    NodeWorkerStart result = sandboxHarness.Job(action, nodeSandboxMode, 1, values: [("own", path_Own), ("other", path_Foreign ?? string.Empty)]);
                    return sandboxHarness.Launcher.Start(new NodeWorkerStart()
                    {
                        JobId = result.JobId,
                        JobDirectory = Path.GetFullPath(Path.Combine(path_Own, "..", "..", "..")),
                        PackageManifest = result.PackageManifest,
                        Paths = result.Paths,
                        InputPaths = new Dictionary<string, IReadOnlyList<string>>() { ["model"] = [path_Own] },
                        InputJson = result.InputJson,
                        MemoryMiB = result.MemoryMiB,
                        Threads = result.Threads,
                    }) ?? throw new InvalidOperationException("The worker did not start.");
                }
            }

            // As the tray leaves them: made before the sandbox of the job exists.
            static string write(string directory_Job)
            {
                string result = Path.Combine(Directory.CreateDirectory(Path.Combine(directory_Job, "inputs", "0")).FullName, "0.txt");
                File.WriteAllText(result, "input");
                return result;
            }
        }

        /// <summary>
        /// Verifies that .NET counts the granted processors, that a job with more threads uses no more of them, and that it runs below the user's own programs.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Processors()
        {
            using SandboxHarness sandboxHarness = new();
            WindowsNodeWorker[] windowsNodeWorkers = [sandboxHarness.Start("processors", threads: 2), sandboxHarness.Start("processors", threads: 3)];

            for (int i = 0; i < windowsNodeWorkers.Length; i++)
            {
                NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorkers[i]);
                JsonNode jsonNode = JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!;
                Assert.Equal(i + 2, (int)jsonNode["count"]!);
                Assert.True((double)jsonNode["used"]! < i + 2.3, jsonNode.ToJsonString());
                Assert.Equal(nameof(ProcessPriorityClass.BelowNormal), (string?)jsonNode["priority"]);
            }
        }

        /// <summary>
        /// Verifies the measurements the server gets: a job that holds 1 GB and uses 20 s of processor time on 2 threads is reported within 10 % (25 §11), and its time covers the work.
        /// <para>Medium test (11 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Measures()
        {
            using SandboxHarness sandboxHarness = new();
            Stopwatch stopwatch = Stopwatch.StartNew();
            using WindowsNodeWorker windowsNodeWorker = sandboxHarness.Launcher.Start(sandboxHarness.Job("measured", NodeSandboxMode.Lpac, 2, 2048)) ?? throw new InvalidOperationException("The worker did not start.");

            NodeWorkerOutcome nodeWorkerOutcome = await windowsNodeWorker.Completion.WaitAsync(TimeSpan.FromSeconds(90));

            Assert.True(nodeWorkerOutcome.Kind == NodeOutboxKind.Complete, string.Concat(nodeWorkerOutcome.ErrorType, " ", nodeWorkerOutcome.Message));
            Assert.InRange(nodeWorkerOutcome.Measures!.PeakMemoryMiB!.Value, 1024 * 0.9, 1024 * 1.1);
            Assert.InRange(nodeWorkerOutcome.Measures.CpuSeconds!.Value, 20 * 0.9, 20 * 1.1);
            Assert.InRange(nodeWorkerOutcome.Measures.RunSeconds!.Value, (double)JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!["seconds"]!, stopwatch.Elapsed.TotalSeconds);
            Assert.Equal(2, nodeWorkerOutcome.Measures.GrantedThreads);
        }

        /// <summary>
        /// Verifies that a job over its memory limit fails alone and says why, while another job in the same budget runs on.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_MemoryLimit()
        {
            using SandboxHarness sandboxHarness = new();
            WindowsNodeWorker windowsNodeWorker_Other = sandboxHarness.Start("stubborn");
            WindowsNodeWorker windowsNodeWorker = sandboxHarness.Start("greedy");

            NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);

            Assert.True((nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason) == (NodeOutboxKind.Fail, NodeJobReason.MemoryLimit), string.Concat(nodeWorkerOutcome.ErrorType, " ", nodeWorkerOutcome.Message, " ", windowsNodeWorker.ErrorText));
            Assert.InRange(nodeWorkerOutcome.Measures!.PeakMemoryMiB!.Value, 256, 512);
            Assert.False(windowsNodeWorker_Other.Completion.IsCompleted);
        }

        /// <summary>
        /// Verifies every way a job can fail by itself, with the reason the user will see.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Fails()
        {
            (string, NodeJobReason, string, string)[] cases =
            [
                ("throw", NodeJobReason.Undefined, "System.ArgumentException", "Wrong input: Łódź"),
                ("thread", NodeJobReason.Undefined, "System.InvalidOperationException", "On another thread"),
                ("text", NodeJobReason.Undefined, "System.InvalidOperationException", "not valid JSON"),
                ("large", NodeJobReason.Undefined, "System.InvalidOperationException", "larger than 1024 KiB"),
                ("exit", NodeJobReason.Crash, "Crash", "0x00000000"),
                ("attack", NodeJobReason.Crash, "Protocol", "cannot be read"),
            ];
            using SandboxHarness sandboxHarness = new();
            foreach ((string action, NodeJobReason nodeJobReason, string errorType, string message) in cases)
            {
                NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(sandboxHarness.Start(action));

                Assert.Equal((NodeOutboxKind.Fail, nodeJobReason, errorType), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason, nodeWorkerOutcome.ErrorType));
                Assert.Contains(message, nodeWorkerOutcome.Message, StringComparison.Ordinal);
                sandboxHarness.AssertNothingLeft();
            }
        }

        /// <summary>
        /// Verifies that a job asked to stop can still save a checkpoint, and that one that does not listen ends when killed.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Stops()
        {
            using SandboxHarness sandboxHarness = new();
            WindowsNodeWorker windowsNodeWorker = sandboxHarness.Start("stop");
            List<NodeWorkerReport> nodeWorkerReports = Reports(windowsNodeWorker);
            await UntilAsync(() => nodeWorkerReports.Exists(x => x.Message == "waiting"));
            windowsNodeWorker.Cancel();
            Assert.Equal(NodeOutboxKind.Canceled, (await EndAsync(windowsNodeWorker)).Kind);
            Assert.Contains(nodeWorkerReports, x => x.CheckpointJson == "{\"last\":true}");

            WindowsNodeWorker windowsNodeWorker_Stubborn = sandboxHarness.Start("stubborn");
            windowsNodeWorker_Stubborn.Cancel();
            await Task.Delay(1000);
            Assert.False(windowsNodeWorker_Stubborn.Completion.IsCompleted);
            windowsNodeWorker_Stubborn.Kill();
            Assert.Equal(NodeOutboxKind.Canceled, (await EndAsync(windowsNodeWorker_Stubborn)).Kind);
            sandboxHarness.AssertNothingLeft();
        }

        /// <summary>
        /// Verifies that a job at its time limit is asked to stop, then ended, and fails as timed out.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_TimeLimit()
        {
            foreach (string action in new string[] { "stop", "stubborn" })
            {
                using SandboxHarness sandboxHarness = new();

                NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(sandboxHarness.Start(action, wallClock: TimeSpan.FromSeconds(1)));

                Assert.Equal((NodeOutboxKind.Fail, NodeJobReason.Timeout), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason));
                sandboxHarness.AssertNothingLeft();
            }
        }

        /// <summary>
        /// Verifies that a job gets its checkpoint back, that the tray confirms a new one, and that one that is broken or too large is refused without ending the job.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Checkpoint()
        {
            using SandboxHarness sandboxHarness = new();
            WindowsNodeWorker windowsNodeWorker = sandboxHarness.Start("checkpoint", checkpointJson: "{\"step\":0}");
            List<NodeWorkerReport> nodeWorkerReports = Reports(windowsNodeWorker);

            JsonNode jsonNode = JsonNode.Parse((await EndAsync(windowsNodeWorker)).ResultJson!)!;

            Assert.Equal(("{\"step\":0}", true, false, false), ((string?)jsonNode["from"], (bool)jsonNode["saved"]!, (bool)jsonNode["broken"]!, (bool)jsonNode["large"]!));
            Assert.Equal("{\"step\":1}", Assert.Single(nodeWorkerReports, x => x.CheckpointJson is not null).CheckpointJson);
        }

        /// <summary>
        /// Verifies that a job that floods the log reaches the tray only a few times a second and with few lines, the last ones, and still completes.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_Flood()
        {
            using SandboxHarness sandboxHarness = new();
            WindowsNodeWorker windowsNodeWorker = sandboxHarness.Start("flood");
            List<NodeWorkerReport> nodeWorkerReports = Reports(windowsNodeWorker);

            NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);

            Assert.Equal(NodeOutboxKind.Complete, nodeWorkerOutcome.Kind);
            Assert.All(nodeWorkerReports, x => Assert.True(x.LogLines is null || x.LogLines.Count <= 200));
            Assert.True(nodeWorkerReports.Count <= (nodeWorkerOutcome.Measures!.RunSeconds * 4) + 2);
            Assert.Equal("19999", nodeWorkerReports.Last(x => x.LogLines is not null).LogLines![^1]);
        }

        /// <summary>
        /// Verifies that closing the budget, as Windows does when the tray crashes, ends every worker.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_BudgetEnds()
        {
            using SandboxHarness sandboxHarness = new();
            WindowsNodeWorker[] windowsNodeWorkers = [sandboxHarness.Start("stubborn"), sandboxHarness.Start("stubborn", NodeSandboxMode.AppContainer)];
            Process[] processes = [.. windowsNodeWorkers.Select(x => Process.GetProcessById(x.ProcessId))];
            Assert.All(processes, x => Assert.False(x.HasExited));

            sandboxHarness.Launcher.Dispose();

            Assert.All(processes, x => Assert.True(x.WaitForExit(5000)));
            await Task.WhenAll(windowsNodeWorkers.Select(EndAsync));
            Array.ForEach(processes, x => x.Dispose());
            sandboxHarness.AssertNothingLeft();
        }

        /// <summary>
        /// Verifies that the processor share holds for all jobs together and that a raised share gives them more.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_CpuShare()
        {
            using SandboxHarness sandboxHarness = new();

            // Two jobs that want half of the computer, or eight processors each.
            int threads = Math.Clamp(Environment.ProcessorCount / 4, 1, 8);
            double wanted = 200.0 * threads / Environment.ProcessorCount;
            double percent_Low = await usedAsync((int)Math.Ceiling(wanted / 4));
            double percent_High = await usedAsync(90);

            // The time to start and end counts too, so the high share is not reached in full.
            Assert.InRange(percent_Low, 0, Math.Ceiling(wanted / 4) * 1.15);
            Assert.True(percent_High > 1.5 * percent_Low, string.Concat(percent_Low, " ", percent_High));

            async Task<double> usedAsync(int percent)
            {
                Assert.True(sandboxHarness.Launcher.TrySetCpuPercent(percent));
                Stopwatch stopwatch = Stopwatch.StartNew();
                WindowsNodeWorker[] windowsNodeWorkers = [sandboxHarness.Start("processors", threads: threads), sandboxHarness.Start("processors", threads: threads)];
                NodeWorkerOutcome[] nodeWorkerOutcomes = await Task.WhenAll(windowsNodeWorkers.Select(EndAsync));
                Assert.All(nodeWorkerOutcomes, x => Assert.Equal(NodeOutboxKind.Complete, x.Kind));
                return 100 * nodeWorkerOutcomes.Sum(x => x.Measures!.CpuSeconds!.Value) / (stopwatch.Elapsed.TotalSeconds * Environment.ProcessorCount);
            }
        }

        /// <summary>
        /// Verifies that a start that is cancelled or cannot succeed leaves no process, profile or folder, and gives the processors back.
        /// </summary>
        [MediumFact]
        public void NodeWorkerLauncher_StartFails()
        {
            using SandboxHarness sandboxHarness = new();
            using CancellationTokenSource cancellationTokenSource = new();
            cancellationTokenSource.Cancel();
            int processors = Environment.ProcessorCount > 64 ? 64 : Environment.ProcessorCount;

            Assert.Throws<OperationCanceledException>(() => sandboxHarness.Launcher.Start(sandboxHarness.Job("sum", NodeSandboxMode.Lpac, processors), cancellationTokenSource.Token));
            sandboxHarness.AssertNothingLeft();

            Assert.Null(sandboxHarness.Launcher.Start(sandboxHarness.Job("sum", NodeSandboxMode.Undefined, 1)));
            Assert.Null(sandboxHarness.Launcher.Start(sandboxHarness.Job("sum", (NodeSandboxMode)3, 1)));
            Assert.Null(sandboxHarness.Launcher.Start(sandboxHarness.Job("sum", NodeSandboxMode.Lpac, 1, 0)));
            Assert.Null(sandboxHarness.Launcher.Start(sandboxHarness.Job("sum", NodeSandboxMode.Lpac, 0)));
            sandboxHarness.AssertNothingLeft();

            // Every processor is free again.
            WindowsNodeWorker? windowsNodeWorker = sandboxHarness.Launcher.Start(sandboxHarness.Job("stubborn", NodeSandboxMode.Lpac, processors));
            Assert.NotNull(windowsNodeWorker);
            Assert.Null(sandboxHarness.Launcher.Start(sandboxHarness.Job("sum", NodeSandboxMode.Lpac, processors, minThreads: processors)));
            windowsNodeWorker.Kill();
            Assert.True(windowsNodeWorker.Completion.Wait(TimeSpan.FromSeconds(20)));
            sandboxHarness.AssertNothingLeft();
        }

        /// <summary>
        /// Verifies that profiles left by a crashed tray are deleted, that one in the way of a start is replaced, and that other profiles stay.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerLauncher_LeftoverProfiles()
        {
            using SandboxHarness sandboxHarness = new();
            NodeWorkerStart nodeWorkerStart = sandboxHarness.Job("sum", NodeSandboxMode.Lpac, 1, values: [("values", new JsonArray(1))]);
            string name = string.Concat(sandboxHarness.ProfilePrefix, nodeWorkerStart.JobId.ToString("N"));
            Assert.NotNull(DiGi.Node.UI.Create.NodeSandboxProfile(name));
            Assert.Equal(NodeOutboxKind.Complete, (await EndAsync(sandboxHarness.Launcher.Start(nodeWorkerStart)!)).Kind);

            string name_Other = "DiGi.Fact.Other." + Guid.NewGuid().ToString("N");
            Assert.NotNull(DiGi.Node.UI.Create.NodeSandboxProfile(name));
            using NodeSandboxProfile nodeSandboxProfile = DiGi.Node.UI.Create.NodeSandboxProfile(name_Other)!;
            sandboxHarness.Launcher.DeleteLeftoverProfiles();

            Assert.Empty(Query.SandboxProfileNames(sandboxHarness.ProfilePrefix));
            Assert.Single(Query.SandboxProfileNames(name_Other));
        }

        /// <summary>
        /// Verifies that the rights on the folder of the worker are set, found again without a change, and refused when a sandbox could write there.
        /// </summary>
        [Fact]
        public void NodeWorkerLauncher_Grants()
        {
            string directory = Directory.CreateTempSubdirectory("digi-node-").FullName;
            try
            {
                Assert.True(DiGi.Node.UI.Modify.TryGrantSandboxRead(directory, ["S-1-15-2-1", "S-1-15-2-2"]));
                Assert.True(DiGi.Node.UI.Modify.TryGrantSandboxRead(directory, ["S-1-15-2-1", "S-1-15-2-2"]));

                string directory_Writable = DiGi.Node.UI.Create.SandboxDirectory(Path.Combine(directory, "a"), "S-1-15-2-1", true)!;
                Assert.Null(DiGi.Node.UI.Create.SandboxDirectory(directory_Writable, "S-1-15-2-1", true));
                Assert.Null(DiGi.Node.UI.Create.SandboxDirectory(Path.Combine(directory, "missing", "a"), "S-1-15-2-1", true));
                Assert.False(DiGi.Node.UI.Modify.TryGrantSandboxRead(Path.Combine(directory, "missing"), ["S-1-15-2-1"]));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Verifies that the cores read from Windows are those .NET counts, each logical processor once.
        /// </summary>
        [Fact]
        public void NodeWorkerLauncher_Cores()
        {
            List<NodeProcessorCore> nodeProcessorCores = DiGi.Node.UI.Create.NodeProcessorCores();

            Assert.NotEmpty(nodeProcessorCores);
            Assert.True(nodeProcessorCores.Sum(x => BitOperations.PopCount(x.Mask)) >= Environment.ProcessorCount);
            Assert.All(nodeProcessorCores.GroupBy(x => x.Group), x => Assert.Equal(x.Sum(y => BitOperations.PopCount(y.Mask)), BitOperations.PopCount(x.Aggregate(0UL, (y, z) => y | z.Mask))));
        }

        private static async Task<NodeWorkerOutcome> EndAsync(WindowsNodeWorker windowsNodeWorker)
        {
            return await windowsNodeWorker.Completion.WaitAsync(TimeSpan.FromSeconds(25));
        }

        private static List<NodeWorkerReport> Reports(WindowsNodeWorker windowsNodeWorker)
        {
            List<NodeWorkerReport> result = [];
            windowsNodeWorker.Reported += (_, x) => result.Add(x);
            return result;
        }

        /// <summary>
        /// A launcher with its own copy of the worker, its own package cache and its own profile names, so that nothing of a real tray is touched.
        /// </summary>
        private sealed class SandboxHarness : IDisposable
        {
            private readonly List<string> directories = [];

            /// <param name="path">A folder of the program to copy whole, or null for the worker of the build.</param>
            public SandboxHarness(string? path = null)
            {
                DirectoryPath = Directory.CreateTempSubdirectory("digi-node-").FullName;
                string directory_App = Directory.CreateDirectory(Path.Combine(DirectoryPath, "app")).FullName;
                string directory_Source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Node.UI", "bin"));
                foreach (string path_Source in path is null ? Array.ConvertAll(["DiGi.Node.Worker.exe", "DiGi.Node.Worker.dll", "DiGi.Node.Worker.deps.json", "DiGi.Node.Worker.runtimeconfig.json", "DiGi.Node.Runtime.dll"], x => Path.Combine(directory_Source, x)) : Directory.GetFiles(path))
                {
                    File.Copy(path_Source, Path.Combine(directory_App, Path.GetFileName(path_Source)));
                }

                ProfilePrefix = string.Concat("DiGi.Fact.", Guid.NewGuid().ToString("N").AsSpan(0, 8), ".");
                Launcher = new NodeWorkerLauncher(Path.Combine(directory_App, "DiGi.Node.Worker.exe"), DiGi.Node.UI.Create.NodeProcessorCores(), ProfilePrefix) { CancelGrace = TimeSpan.FromSeconds(2) };
                Assert.True(Launcher.TryPrepare(90));

                string directory_Cache = DiGi.Node.UI.Create.SandboxDirectory(Path.Combine(DirectoryPath, "cache"), Launcher.CapabilitySid!, false)!;
                PackagePath = Path.Combine(directory_Cache, string.Concat(new string('0', 64), ".dll"));
                File.Copy(typeof(NodeSandboxTask).Assembly.Location, PackagePath);
            }

            public string DirectoryPath { get; }

            public NodeWorkerLauncher Launcher { get; }

            public string PackagePath { get; }

            public string ProfilePrefix { get; }

            public void AssertNothingLeft()
            {
                Assert.Empty(Query.SandboxProfileNames(ProfilePrefix));
                Assert.All(directories, x => Assert.Empty(Directory.EnumerateFileSystemEntries(x)));
                Assert.DoesNotContain(Process.GetProcessesByName("DiGi.Node.Worker"), x => FileName(x)?.StartsWith(DirectoryPath, StringComparison.OrdinalIgnoreCase) == true);

                // A process of another run that starts or ends at this moment cannot be read yet, or is gone.
                static string? FileName(Process process)
                {
                    for (int i = 0; ; i++)
                    {
                        try
                        {
                            return process.HasExited ? null : process.MainModule?.FileName;
                        }
                        catch (Exception exception) when (i < 100 && exception is (System.ComponentModel.Win32Exception or InvalidOperationException))
                        {
                            Thread.Sleep(20);
                        }
                    }
                }
            }

            public void Dispose()
            {
                Launcher.Dispose();
                Launcher.DeleteLeftoverProfiles();
                DiGi.Node.UI.Modify.TryDeleteDirectory(DirectoryPath, 50);
            }

            public NodeWorkerStart Job(string action, NodeSandboxMode nodeSandboxMode, int threads, int memoryMiB = 512, int minThreads = 1, string? checkpointJson = null, TimeSpan? wallClock = null, params (string Name, JsonNode Value)[] values)
            {
                Guid jobId = Guid.NewGuid();
                string directory = Directory.CreateDirectory(Path.Combine(DirectoryPath, "jobs", jobId.ToString("D"))).FullName;
                directories.Add(directory);
                JsonObject jsonObject = new() { ["do"] = action };
                foreach ((string name, JsonNode value) in values)
                {
                    jsonObject[name] = value;
                }

                PackageManifest packageManifest = new(
                    "digi.test",
                    "1.0.0",
                    PackageTrust.System,
                    PackageKind.Task,
                    1,
                    "net10.0",
                    ["Microsoft.NETCore.App"],
                    new PackageEntryPoint("Task.dll", typeof(NodeSandboxTask).FullName),
                    null,
                    nodeSandboxMode,
                    "{}",
                    [new PackageFile("lib/Task.dll", new string('0', 64), 1)],
                    new PackageExecution(true, true, 5, false),
                    null,
                    new PackageResources(minThreads, 0, 1),
                    new PackageLimits(60, memoryMiB, null, null));
                return new NodeWorkerStart() { JobId = jobId, JobDirectory = directory, PackageManifest = packageManifest, Paths = new Dictionary<string, string>() { ["lib/Task.dll"] = PackagePath }, InputJson = jsonObject.ToJsonString(), MemoryMiB = memoryMiB, Threads = threads, CheckpointJson = checkpointJson, WallClock = wallClock };
            }

            public WindowsNodeWorker Start(string action, NodeSandboxMode nodeSandboxMode = NodeSandboxMode.Lpac, int threads = 2, string? checkpointJson = null, TimeSpan? wallClock = null, params (string Name, JsonNode Value)[] values)
            {
                return Launcher.Start(Job(action, nodeSandboxMode, threads, checkpointJson: checkpointJson, wallClock: wallClock, values: values)) ?? throw new InvalidOperationException("The worker did not start.");
            }
        }
    }
}
