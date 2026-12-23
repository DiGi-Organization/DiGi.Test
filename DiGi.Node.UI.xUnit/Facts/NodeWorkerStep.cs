extern alias Worker;

using DiGi.Core.Interfaces;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Runtime.Interfaces;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Worker::DiGi.Node.Worker.Classes;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies in both sandboxes that the real worker runs a step: it reads objects and a file, gives objects and a file, and the tray hears of each output once, has them in the outbox when the job ends, and the sandbox folder is gone.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerStep_Completes()
        {
            foreach (NodeSandboxMode nodeSandboxMode in new NodeSandboxMode[] { NodeSandboxMode.AppContainer, NodeSandboxMode.Lpac })
            {
                using SandboxHarness sandboxHarness = new();
                using WindowsNodeWorker windowsNodeWorker = StartStep(sandboxHarness, "sum", nodeSandboxMode);
                NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);

                Assert.True(nodeWorkerOutcome.Kind == NodeOutboxKind.Complete, string.Concat(nodeWorkerOutcome.ErrorType, " ", nodeWorkerOutcome.Message, " ", windowsNodeWorker.ErrorText));
                JsonNode jsonNode = JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!;
                Assert.Equal((3.5, "a,b"), ((double)jsonNode["sum"]!, (string?)jsonNode["written"]));
                Assert.EndsWith(@"\scratch", (string?)jsonNode["scratch"], StringComparison.Ordinal);
                Assert.Equal([("con", 0L, "report.csv", "text/csv"), ("doubled", 0L, null, null)], windowsNodeWorker.Outputs.Select(x => (x.Name, x.Id, x.FileName, x.MediaType)));

                Assert.Equal([("doubled", 1), ("con", 1)], nodeWorkerOutcome.Outputs!.Select(x => (x.Name, x.PartCount)));
                string directory_Outbox = Assert.Single(Directory.GetDirectories(Path.Combine(sandboxHarness.DirectoryPath, "outbox")));
                Assert.Equal([3d, 4d], Core.Convert.ToDiGi<NodeSandboxObject>(CollectContent(directory_Outbox, 0, 1))!.Select(x => x!.Number));
                Assert.Equal("a,b", Encoding.UTF8.GetString(CollectContent(directory_Outbox, 1, 1)));
                Assert.Equal(["inputs"], Directory.GetDirectories(Assert.Single(Directory.GetDirectories(Path.Combine(sandboxHarness.DirectoryPath, "jobs")))).Select(Path.GetFileName));
                Assert.Empty(Query.SandboxProfileNames(sandboxHarness.ProfilePrefix));
            }
        }

        /// <summary>
        /// Verifies the other ends of a step: without a summary it still has a result, a failure keeps its reason, and no result, no output where one belongs, a task in its place and an output line of job code fail the job.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerStep_Ends()
        {
            using SandboxHarness sandboxHarness = new();
            NodeWorkerOutcome[] nodeWorkerOutcomes = await Task.WhenAll(new string[] { "quiet", "fail", "null", "forge", "task", "nothing" }.Select(async x =>
            {
                using WindowsNodeWorker windowsNodeWorker = StartStep(sandboxHarness, x, NodeSandboxMode.Lpac, x == "task" ? typeof(NodeSandboxTask) : typeof(NodeSandboxStep));
                return await EndAsync(windowsNodeWorker);
            }));

            Assert.Equal((NodeOutboxKind.Complete, "{}"), (nodeWorkerOutcomes[0].Kind, nodeWorkerOutcomes[0].ResultJson));
            Assert.Equal((NodeOutboxKind.Fail, "StepFailed", "No roof: Łódź"), (nodeWorkerOutcomes[1].Kind, nodeWorkerOutcomes[1].ErrorType, nodeWorkerOutcomes[1].Message));
            Assert.Equal((NodeOutboxKind.Fail, "The step gave no result."), (nodeWorkerOutcomes[2].Kind, nodeWorkerOutcomes[2].Message));
            Assert.Equal((NodeOutboxKind.Fail, "Protocol"), (nodeWorkerOutcomes[3].Kind, nodeWorkerOutcomes[3].ErrorType));
            Assert.Contains("is no INodeStep", nodeWorkerOutcomes[4].Message, StringComparison.Ordinal);
            Assert.Equal((NodeOutboxKind.Fail, NodeJobReason.OutputMismatch), (nodeWorkerOutcomes[5].Kind, nodeWorkerOutcomes[5].Reason));

            // Only the quiet one kept something.
            Assert.Single(Directory.GetDirectories(Path.Combine(sandboxHarness.DirectoryPath, "outbox")));
        }

        /// <summary>
        /// Verifies that a job killed while its outputs are collected ends as canceled and leaves nothing in the outbox, so that it runs again, and that a step does not start when nothing would take its outputs.
        /// </summary>
        [MediumFact]
        public async Task NodeWorkerStep_KilledWhileCollecting()
        {
            using SandboxHarness sandboxHarness = new();
            Assert.Throws<InvalidOperationException>(() => StartStep(sandboxHarness, "sum", NodeSandboxMode.Lpac, isCollected: false));

            TaskCompletionSource<WindowsNodeWorker> taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
            bool isCollecting = false;
            using WindowsNodeWorker windowsNodeWorker = StartStep(sandboxHarness, "sum", NodeSandboxMode.Lpac, func_HasSpace: () =>
            {
                WindowsNodeWorker windowsNodeWorker_Collecting = taskCompletionSource.Task.GetAwaiter().GetResult();
                isCollecting = windowsNodeWorker_Collecting.IsCollecting;
                windowsNodeWorker_Collecting.Kill();
                return true;
            });
            taskCompletionSource.SetResult(windowsNodeWorker);

            NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);
            Assert.True(isCollecting);
            Assert.Equal((NodeOutboxKind.Canceled, null), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.ResultJson));
            Assert.Empty(Directory.GetDirectories(Path.Combine(sandboxHarness.DirectoryPath, "outbox")));
        }

        /// <summary>
        /// Verifies that two packages, each with its own copy of DiGi.Core, read and write the same objects, and that neither takes an object of the other.
        /// </summary>
        [Fact]
        public void NodeWorkerStep_TwoCopiesOfCore()
        {
            using StepHarness stepHarness = new();
            StepPackage[] stepPackages = [new(), new()];
            string path = stepHarness.Write(new NodeSandboxObject(1.5, new NodeSandboxObject(double.NaN)), new NodeSandboxObject(2));

            List<object> values = [.. stepPackages.Select(x => x.Read(typeof(NodeSandboxObject), path).Values![0]!)];
            Assert.NotEqual(values[0].GetType(), values[1].GetType());
            Assert.All(values, x => Assert.NotEqual(typeof(NodeSandboxObject), x.GetType()));

            for (int i = 0; i < 2; i++)
            {
                NodeSandboxObject nodeSandboxObject = Core.Convert.ToDiGi<NodeSandboxObject>(stepPackages[i].NodePackageSerializer.Write(values[i]))![0];
                Assert.Equal((1.5, double.NaN), (nodeSandboxObject.Number, ((NodeSandboxObject)nodeSandboxObject.Inner!).Number));
                foreach (object value in new object[] { values[1 - i], nodeSandboxObject, "text" })
                {
                    Assert.Throws<ArgumentException>(() => stepPackages[i].NodePackageSerializer.Write(value));
                }
            }
        }

        /// <summary>
        /// Verifies that content that does not fit gives null and that no object was made on the way: another type, one the package does not bring, one that is no DiGi object, the placeholder of DiGi.Core, also deep inside the last object.
        /// </summary>
        [Fact]
        public void NodeWorkerStep_RefusesBeforeMaking()
        {
            using StepHarness stepHarness = new();
            StepPackage stepPackage = new();
            string path_Made = Path.Combine(stepHarness.DirectoryPath, "made.txt");
            string good = Core.Convert.ToSystem_String((ISerializableObject)new NodeSandboxObject(1))!;
            string path_Good = stepHarness.WriteText($"[{good},{good}]");

            Environment.SetEnvironmentVariable(NodeSandboxObject.Variable, path_Made);
            try
            {
                Assert.Null(stepPackage.Read(typeof(Core.Classes.TypeReference), path_Good).Values);
                Assert.Null(stepPackage.Read(typeof(NodeSandboxObject), path_Good, 1).Values);

                string name = Core.Query.FullTypeName(typeof(NodeSandboxObject))!;
                foreach (string typeName in new string[] { "DiGi.Unknown.Classes.A,DiGi.Unknown", "System.Text.StringBuilder,System.Private.CoreLib", "DiGi.Node.UI.xUnit.NodeSandboxStep,DiGi.Node.UI.xUnit", "DiGi.Core.Classes.SerializableObjectWrapper,DiGi.Core", "DiGi.Core.Classes.SerializableObject,DiGi.Core", "DiGi.Node.UI.xUnit.NodeSandboxObject", "[[", "" })
                {
                    string bad = $"{{\"_type\":{JsonSerializer.Serialize(typeName)}}}";
                    foreach (string json in new string[] { $"[{good},{bad}]", $"[{good},{{\"_type\":\"{name}\",\"Number\":1,\"Other\":[{{\"a\":{bad}}}]}}]" })
                    {
                        (System.Collections.IList? values, string? message) = stepPackage.Read(typeof(NodeSandboxObject), stepHarness.WriteText(json));
                        Assert.True(values is null && message is not null, json);
                    }
                }

                foreach (string json in new string[] { $"[{good},{{\"Number\":1}}]", $"[{good},1]", good, "[[]]" })
                {
                    Assert.Null(stepPackage.Read(typeof(NodeSandboxObject), stepHarness.WriteText(json)).Values);
                }

                Assert.False(File.Exists(path_Made));

                // The file is written when one is made, so its absence says something.
                Assert.Equal(2, stepPackage.Read(typeof(NodeSandboxObject), path_Good).Values!.Count);
                Assert.Equal(2, File.ReadAllLines(path_Made).Length);
            }
            finally
            {
                Environment.SetEnvironmentVariable(NodeSandboxObject.Variable, null);
            }

            // What a constructor of the package says reaches the user.
            Assert.Contains("negative", Assert.Throws<ArgumentOutOfRangeException>(() => stepPackage.Read(typeof(NodeSandboxObject), stepHarness.WriteText($"[{good.Replace("\"Number\":1", "\"Number\":-1", StringComparison.Ordinal)}]"))).Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that objects are read whole and in order when they and their texts are longer than the buffer, whatever white space is between them, and that an empty list is one.
        /// </summary>
        [Fact]
        public void NodeWorkerStep_ReadsLargeObjects()
        {
            using StepHarness stepHarness = new();
            StepPackage stepPackage = new();
            string name = Core.Query.FullTypeName(typeof(NodeSandboxObject))!;
            StringBuilder stringBuilder = new("[ ");
            for (int i = 0; i < 300; i++)
            {
                stringBuilder.Append(i == 0 ? string.Empty : " ,\n ").Append("{\"Text\":\"").Append('ł', i % 100 == 7 ? 200_000 : i * 5).Append("\",\"Number\":").Append(i).Append(", \"_type\" : \"").Append(name).Append("\"}");
            }

            string path = stepHarness.WriteText(stringBuilder.Append(" ]\n").ToString());

            System.Collections.IList values = stepPackage.Read(typeof(NodeSandboxObject), path).Values!;
            Assert.Equal(Enumerable.Range(0, 300).Select(x => (double)x), values.Cast<object>().Select(x => (double)x.GetType().GetProperty("Number")!.GetValue(x)!));
            Assert.Empty(stepPackage.Read(typeof(NodeSandboxObject), stepHarness.WriteText("[]")).Values!);
            using CancellationTokenSource cancellationTokenSource = new();
            cancellationTokenSource.Cancel();
            Assert.Throws<OperationCanceledException>(() => stepPackage.NodePackageSerializer.Read<object>(path, 1000, cancellationTokenSource.Token));
        }

        /// <summary>
        /// Verifies what a step gets of its inputs: objects never as a stream, files never as objects, and one only where there is exactly one.
        /// </summary>
        [Fact]
        public async Task NodeWorkerStep_Inputs()
        {
            using StepHarness stepHarness = new();
            string path_One = stepHarness.Write(new NodeSandboxObject(1));
            string path_Two = stepHarness.Write(new NodeSandboxObject(1), new NodeSandboxObject(2));
            string path_File = stepHarness.WriteText("a,b");
            JsonArray jsonArray =
            [
                StepHarness.Input("one", true, path_One),
                StepHarness.Input("two", true, path_Two),
                StepHarness.Input("pair", true, path_One, path_One),
                StepHarness.Input("none", true),
                StepHarness.Input("file", false, path_File),
                StepHarness.Input("files", false, path_File, path_File),
            ];
            using NodeStepContext nodeStepContext = stepHarness.Context(jsonArray, []);

            Assert.Equal("{\"do\":1}", nodeStepContext.ParametersJson);
            Assert.Equal(6, nodeStepContext.Inputs.Count);
            Assert.NotNull(await nodeStepContext.Inputs["one"].SingleAsync<object>());
            foreach (string name in new string[] { "two", "pair", "none", "file", "files" })
            {
                Assert.Null(await nodeStepContext.Inputs[name].SingleAsync<object>());
            }

            Assert.Equal(path_File, await nodeStepContext.Inputs["file"].SingleFileAsync());
            foreach (string name in new string[] { "one", "none", "files" })
            {
                Assert.Null(await nodeStepContext.Inputs[name].SingleFileAsync());
            }

            INodeStepArtifact nodeStepArtifact = nodeStepContext.Inputs["file"].Artifacts[0];
            Assert.Equal((new string('a', 64), "a.csv", "text/csv"), (nodeStepArtifact.Sha256, nodeStepArtifact.FileName, nodeStepArtifact.MediaType));
            Assert.Equal((9, 7), (nodeStepContext.Inputs["file"].ExpectedCount, nodeStepContext.Inputs["file"].ActualCount));
            Assert.Null(await nodeStepArtifact.ObjectsAsync<object>());
            using (StreamReader streamReader = new((await nodeStepArtifact.OpenAsync())!))
            {
                Assert.Equal("a,b", streamReader.ReadToEnd());
            }

            Assert.Null(await nodeStepContext.Inputs["one"].Artifacts[0].OpenAsync());
            Assert.Equal(2, (await nodeStepContext.Inputs["two"].Artifacts[0].ObjectsAsync<object>())!.Count);
        }

        /// <summary>
        /// Verifies what an output takes: a name of the manifest, its own kind, one where it takes one, a file of the folder of the step, and nothing after the end. What was refused leaves nothing.
        /// </summary>
        [Fact]
        public async Task NodeWorkerStep_Outputs()
        {
            using StepHarness stepHarness = new();
            JsonArray jsonArray =
            [
                StepHarness.Output("model", true, true),
                StepHarness.Output("models", true, false),
                StepHarness.Output("table", false, true, "text/csv"),
                StepHarness.Output("files", false, false, "text/csv", "Application/JSON"),
                StepHarness.Output("empty", true, false),
            ];
            using NodeStepContext nodeStepContext = stepHarness.Context([], jsonArray);
            object value = stepHarness.StepPackage.Read(typeof(NodeSandboxObject), stepHarness.Write(new NodeSandboxObject(1))).Values![0]!;
            foreach (string name in new string[] { "a.csv", "b.json", "c.epw" })
            {
                File.WriteAllText(Path.Combine(nodeStepContext.ScratchDirectory!, name), name);
            }

            await nodeStepContext.AddOutputAsync("model", value);
            await Assert.ThrowsAsync<InvalidOperationException>(() => nodeStepContext.AddOutputAsync("model", value));
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepContext.AddOutputAsync("Model", value));
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepContext.AddOutputAsync("table", value));
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepContext.AddOutputAsync("models", new NodeSandboxObject(1)));

            // Several at once end in one list; what is cancelled on the way leaves no half object.
            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => nodeStepContext.AddOutputAsync("models", value)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nodeStepContext.AddOutputAsync("models", value, new CancellationToken(true)));

            // The only media type counts whatever the ending; of several the ending decides.
            await nodeStepContext.AddOutputFileAsync("table", "c.epw");
            await Assert.ThrowsAsync<InvalidOperationException>(() => nodeStepContext.AddOutputFileAsync("table", "a.csv"));
            await nodeStepContext.AddOutputFileAsync("files", Path.Combine(nodeStepContext.ScratchDirectory!, "a.csv"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => nodeStepContext.AddOutputFileAsync("files", "c.epw"));
            await Assert.ThrowsAsync<FileNotFoundException>(() => nodeStepContext.AddOutputFileAsync("files", "none.csv"));
            await nodeStepContext.AddOutputFileAsync("files", "b.json");
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepContext.AddOutputFileAsync("model", "a.csv"));
            string path_Outside = Path.Combine(stepHarness.DirectoryPath, "scratch2.csv");
            File.WriteAllText(path_Outside, "outside");
            foreach (string path in new string[] { path_Outside, @"..\scratch2.csv", "." })
            {
                await Assert.ThrowsAsync<ArgumentException>(() => nodeStepContext.AddOutputFileAsync("files", path));
            }

            // The copy is the output, not the file of the step.
            File.WriteAllText(Path.Combine(nodeStepContext.ScratchDirectory!, "a.csv"), "changed");

            nodeStepContext.Close();
            await Assert.ThrowsAsync<InvalidOperationException>(() => nodeStepContext.AddOutputAsync("empty", value));

            Assert.Single(objects(0));
            Assert.Equal(20, objects(1).Count);
            Assert.Equal("a.csv", File.ReadAllText(stepHarness.OutputPath(3, 0)));
            Assert.Equal(["0/0", "1/0", "2/0", "3/0", "3/1"], Directory.EnumerateFiles(Path.Combine(stepHarness.DirectoryPath, "outputs"), "*", SearchOption.AllDirectories).Select(x => string.Concat(Path.GetFileName(Path.GetDirectoryName(x)), "/", Path.GetFileName(x))).Order(StringComparer.Ordinal));
            Assert.Equal(
                [("table", 0L, "c.epw", "text/csv"), ("files", 0L, "a.csv", "text/csv"), ("files", 1L, "b.json", "Application/JSON"), ("model", 0L, null, null), ("models", 0L, null, null)],
                stepHarness.Messages().Where(x => x.NodeWorkerMessageType == NodeWorkerMessageType.Output).Select(x => (x.Name, x.Id, x.FileName, x.MediaType)));

            List<NodeSandboxObject> objects(int index) => Core.Convert.ToDiGi<NodeSandboxObject>(File.ReadAllBytes(stepHarness.OutputPath(index, 0)))!;
        }

        /// <summary>
        /// Verifies that an object whose writing was cancelled halfway leaves the list whole, whenever that happens.
        /// </summary>
        [Fact]
        public async Task NodeWorkerStep_CancelledOutput()
        {
            using StepHarness stepHarness = new();
            using MemoryStream memoryStream = new();
            string directory = Path.Combine(stepHarness.DirectoryPath, "outputs");
            using NodeStepOutput nodeStepOutput = new(new NodeWorkerChannel(memoryStream), "models", true, false, [], directory);
            byte[] bytes = Encoding.UTF8.GetBytes($"{{\"a\":\"{new string('a', 8 * 1024 * 1024)}\"}}");

            int count = 0;
            for (int i = 0; i < 12; i++)
            {
                using CancellationTokenSource cancellationTokenSource = new();
                Task task = nodeStepOutput.AddObjectAsync(bytes, i % 4 == 0 ? CancellationToken.None : cancellationTokenSource.Token);
                cancellationTokenSource.Cancel();
                try
                {
                    await task;
                    count++;
                }
                catch (OperationCanceledException)
                {
                }
            }

            nodeStepOutput.Close();
            Assert.InRange(count, 3, 12);
            using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "0")));
            Assert.Equal(count, jsonDocument.RootElement.GetArrayLength());
        }

        /// <summary>
        /// Verifies the start line of a step, and that none is made when the inputs are not those of the request.
        /// </summary>
        [Fact]
        public void NodeWorkerStep_StartLine()
        {
            PackageManifest packageManifest = StepManifest(typeof(NodeSandboxStep), NodeSandboxMode.Lpac);
            Dictionary<string, string> paths = new() { ["lib/Step.dll"] = "a", ["lib/DiGi.Core.dll"] = "b" };
            NodeStepRequest nodeStepRequest = new("{\"do\":1}", [new NodeStepRequestInput("weather", NodeArtifactKind.File, 3, 2, ["x", "y"], ["Łódź.epw", "b.epw"], ["text/csv", "text/plain"])]);
            string inputJson = Core.Convert.ToSystem_String((ISerializableObject)nodeStepRequest)!;

            JsonNode jsonNode = JsonNode.Parse(line(new() { ["weather"] = ["0", "1"] }, inputJson)!)!;
            Assert.Equal((true, "{\"do\":1}"), ((bool)jsonNode["isStep"]!, (string?)jsonNode["json"]));
            Assert.Equal("{\"name\":\"weather\",\"isObject\":false,\"expectedCount\":3,\"actualCount\":2,\"artifacts\":[{\"path\":\"0\",\"sha256\":\"x\",\"fileName\":\"Łódź.epw\",\"mediaType\":\"text/csv\"},{\"path\":\"1\",\"sha256\":\"y\",\"fileName\":\"b.epw\",\"mediaType\":\"text/plain\"}]}", jsonNode["inputs"]![0]!.ToJsonString(new JsonSerializerOptions() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Assert.Equal("[{\"name\":\"doubled\",\"isObject\":true,\"isSingle\":false,\"mediaTypes\":[]},{\"name\":\"con\",\"isObject\":false,\"isSingle\":true,\"mediaTypes\":[\"text/csv\"]}]", jsonNode["outputs"]!.ToJsonString());

            Assert.Null(line(new() { ["weather"] = ["0"] }, inputJson));
            Assert.Null(line(new() { ["Weather"] = ["0", "1"] }, inputJson));
            Assert.Null(line(null, inputJson));
            Assert.Null(line([], "[]"));

            string? line(Dictionary<string, IReadOnlyList<string>>? inputPaths, string json) => Create.NodeWorkerStartLine(packageManifest, paths, json, null, "s", inputPaths);
        }

        private static PackageManifest StepManifest(Type type, NodeSandboxMode nodeSandboxMode)
        {
            return new PackageManifest(
                "digi.test",
                "1.0.0",
                PackageTrust.System,
                PackageKind.Step,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("Step.dll", type.FullName),
                null,
                nodeSandboxMode,
                "{}",
                [new PackageFile("lib/Step.dll", new string('0', 64), 1), new PackageFile("lib/DiGi.Core.dll", new string('1', 64), 1)],
                new PackageExecution(true, true, 5, false),
                null,
                new PackageResources(1, 0, 1),
                new PackageLimits(60, 512, null, 1),
                packagePorts_Input: [new PackagePort("models", NodeArtifactKind.Object, PackagePortCount.Many, [typeof(NodeSandboxObject).FullName!], null), new PackagePort("weather", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])],
                packagePorts_Output: [new PackagePort("doubled", NodeArtifactKind.Object, PackagePortCount.Many, [typeof(NodeSandboxObject).FullName!], null), new PackagePort("con", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])]);
        }

        private static WindowsNodeWorker StartStep(SandboxHarness sandboxHarness, string action, NodeSandboxMode nodeSandboxMode, Type? type = null, bool isCollected = true, Func<bool>? func_HasSpace = null)
        {
            Guid jobId = Guid.NewGuid();
            string directory = Path.Combine(sandboxHarness.DirectoryPath, "jobs", jobId.ToString("D"));
            string directory_Inputs = Directory.CreateDirectory(Path.Combine(directory, "inputs")).FullName;
            string path_Models = Path.Combine(directory_Inputs, "0");
            string path_Weather = Path.Combine(directory_Inputs, "1.csv");
            File.WriteAllText(path_Models, Core.Convert.ToSystem_String((IEnumerable<ISerializableObject>)[new NodeSandboxObject(1.5), new NodeSandboxObject(2)]));
            File.WriteAllText(path_Weather, "a,b");

            string path_Core = Path.Combine(Path.GetDirectoryName(sandboxHarness.PackagePath)!, "core.dll");
            if (!File.Exists(path_Core))
            {
                File.Copy(typeof(ISerializableObject).Assembly.Location, path_Core);
            }

            NodeStepRequest nodeStepRequest = new(
                new JsonObject() { ["do"] = action }.ToJsonString(),
                [new NodeStepRequestInput("models", NodeArtifactKind.Object, 2, 2, [new string('a', 64)], null, null), new NodeStepRequestInput("weather", NodeArtifactKind.File, 1, 1, [new string('b', 64)], ["w.csv"], ["text/csv"])]);
            PackageManifest packageManifest = StepManifest(type ?? typeof(NodeSandboxStep), nodeSandboxMode);
            return sandboxHarness.Launcher.Start(new NodeWorkerStart()
            {
                JobId = jobId,
                JobDirectory = directory,
                PackageManifest = packageManifest,
                NodeOutputCollector = isCollected ? new NodeOutputCollector(packageManifest, new NodeOutboxStore(sandboxHarness.DirectoryPath).OutputDirectory(jobId), func_HasSpace) : null,
                Paths = new Dictionary<string, string>() { ["lib/Step.dll"] = sandboxHarness.PackagePath, ["lib/DiGi.Core.dll"] = path_Core },
                InputPaths = new Dictionary<string, IReadOnlyList<string>>() { ["models"] = [path_Models], ["weather"] = [path_Weather] },
                InputJson = Core.Convert.ToSystem_String((ISerializableObject)nodeStepRequest),
                MemoryMiB = 512,
                Threads = 1,
            }) ?? throw new InvalidOperationException("The worker did not start.");
        }

        /// <summary>
        /// The assemblies of a step package in a load context of their own, as in the worker.
        /// </summary>
        private sealed class StepPackage
        {
            private readonly NodePackageLoadContext nodePackageLoadContext = new(new Dictionary<string, string>() { ["lib/DiGi.Node.UI.xUnit.dll"] = typeof(NodeSandboxObject).Assembly.Location, ["lib/DiGi.Core.dll"] = typeof(ISerializableObject).Assembly.Location });

            public StepPackage()
            {
                NodePackageSerializer = new NodePackageSerializer(nodePackageLoadContext);
            }

            public NodePackageSerializer NodePackageSerializer { get; }

            // Reads as code of the package would, whose types these facts cannot name.
            public (System.Collections.IList? Values, string? Message) Read(Type type, string path, int maxCount = int.MaxValue)
            {
                Type type_Package = nodePackageLoadContext.LoadFromAssemblyName(new AssemblyName(type.Assembly.GetName().Name!)).GetType(type.FullName!)!;
                MethodInfo methodInfo = typeof(NodePackageSerializer).GetMethod(nameof(NodePackageSerializer.Read))!.MakeGenericMethod(type_Package);
                System.Runtime.CompilerServices.ITuple tuple = (System.Runtime.CompilerServices.ITuple)methodInfo.Invoke(NodePackageSerializer, BindingFlags.DoNotWrapExceptions, null, [path, maxCount, CancellationToken.None], null)!;
                return ((System.Collections.IList?)tuple[0], (string?)tuple[1]);
            }
        }

        /// <summary>
        /// A step context without a process: what it writes to the tray goes to memory.
        /// </summary>
        private sealed class StepHarness : IDisposable
        {
            private readonly MemoryStream memoryStream = new();
            private int count;
            private NodeJobContext? nodeJobContext;

            public string DirectoryPath { get; } = Directory.CreateTempSubdirectory("digi-node-").FullName;

            public StepPackage StepPackage { get; } = new();

            public static JsonObject Input(string name, bool isObject, params string[] paths)
            {
                return new JsonObject() { ["name"] = name, ["isObject"] = isObject, ["expectedCount"] = 9, ["actualCount"] = 7, ["artifacts"] = new JsonArray([.. paths.Select(x => new JsonObject() { ["path"] = x, ["sha256"] = new string('a', 64), ["fileName"] = isObject ? null : "a.csv", ["mediaType"] = isObject ? null : "text/csv" })]) };
            }

            public static JsonObject Output(string name, bool isObject, bool isSingle, params string[] mediaTypes)
            {
                return new JsonObject() { ["name"] = name, ["isObject"] = isObject, ["isSingle"] = isSingle, ["mediaTypes"] = new JsonArray([.. mediaTypes.Select(x => (JsonNode)x)]) };
            }

            public NodeStepContext Context(JsonArray jsonArray_Inputs, JsonArray jsonArray_Outputs)
            {
                NodeWorkerChannel nodeWorkerChannel = new(memoryStream);
                nodeJobContext = new NodeJobContext(nodeWorkerChannel, "{\"do\":1}", null, Directory.CreateDirectory(Path.Combine(DirectoryPath, "scratch")).FullName, 1000);
                using JsonDocument jsonDocument = JsonDocument.Parse(new JsonObject() { ["inputs"] = jsonArray_Inputs, ["outputs"] = jsonArray_Outputs }.ToJsonString());
                return new NodeStepContext(nodeJobContext, StepPackage.NodePackageSerializer, nodeWorkerChannel, jsonDocument.RootElement, Path.Combine(DirectoryPath, "outputs"));
            }

            public void Dispose()
            {
                nodeJobContext?.Dispose();
                DiGi.Node.UI.Modify.TryDeleteDirectory(DirectoryPath, 10);
            }

            public List<NodeWorkerMessage> Messages()
            {
                return [.. Encoding.UTF8.GetString(memoryStream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => Create.NodeWorkerMessage(x)!)];
            }

            public string OutputPath(int index_Output, int index)
            {
                return Path.Combine(DirectoryPath, "outputs", index_Output.ToString(System.Globalization.CultureInfo.InvariantCulture), index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            public string Write(params NodeSandboxObject[] nodeSandboxObjects)
            {
                return WriteText(Core.Convert.ToSystem_String((IEnumerable<ISerializableObject>)nodeSandboxObjects, Core.Settings.SerializationManager.JsonSerializerOptions)!);
            }

            public string WriteText(string text)
            {
                string result = Path.Combine(DirectoryPath, string.Concat("input", (count++).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                File.WriteAllText(result, text);
                return result;
            }
        }
    }
}
