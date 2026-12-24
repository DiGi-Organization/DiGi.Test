using DiGi.Core.Interfaces;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Runtime.Enums;
using DiGi.Node.Runtime.Testing.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies a context nothing was given to: no inputs, no parameters, no tools and no checkpoint, an empty folder that goes with it, and every output refused.
        /// </summary>
        [Fact]
        public async Task NodeStepTestContext_Empty()
        {
            string directory;
            using (NodeStepTestContext nodeStepTestContext = Runtime.Testing.Create.NodeStepTestContext())
            {
                directory = nodeStepTestContext.ScratchDirectory!;
                Assert.Empty(nodeStepTestContext.Inputs);
                Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
                Assert.Equal((null, null, null), (nodeStepTestContext.ParametersJson, nodeStepTestContext.CheckpointJson, nodeStepTestContext.ToolDirectory("energyplus")));
                await Assert.ThrowsAsync<ArgumentException>(() => nodeStepTestContext.AddOutputAsync("results", NodeStepPort("a")));
                Assert.Empty(nodeStepTestContext.Outputs);
            }

            Assert.False(Directory.Exists(directory));
            Assert.False(Directory.Exists(Path.GetDirectoryName(directory)));
        }

        /// <summary>
        /// Verifies that outputs are recorded in the order of the calls and as they were then, and that everything the worker refuses is refused: an undeclared name, a second one of an output that takes one, the other kind, a value that is no DiGi object, and a file outside the folder of the step (DiGi.Node#13).
        /// </summary>
        [Fact]
        public async Task NodeStepTestContext_Outputs()
        {
            using NodeStepTestContext nodeStepTestContext = Runtime.Testing.Create.NodeStepTestContext(packagePorts:
            [
                new PackagePort("results", NodeArtifactKind.Object, PackagePortCount.Many, null, null),
                new PackagePort("total", NodeArtifactKind.Object, PackagePortCount.One, null, null),
                new PackagePort("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"]),
            ]);

            string path = Path.Combine(nodeStepTestContext.ScratchDirectory!, "map.csv");
            await File.WriteAllTextAsync(path, "first");

            await nodeStepTestContext.AddOutputAsync("results", NodeStepPort("a"));
            await nodeStepTestContext.AddOutputFileAsync("map", "map.csv");
            await nodeStepTestContext.AddOutputAsync("total", NodeStepPort("b"));
            await nodeStepTestContext.AddOutputAsync("results", NodeStepPort("c"));
            await File.WriteAllTextAsync(path, "second");

            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepTestContext.AddOutputAsync("Results", NodeStepPort("x")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => nodeStepTestContext.AddOutputAsync("total", NodeStepPort("x")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => nodeStepTestContext.AddOutputFileAsync("map", path));
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepTestContext.AddOutputAsync("map", NodeStepPort("x")));
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepTestContext.AddOutputFileAsync("results", path));
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepTestContext.AddOutputAsync("results", "text"));
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepTestContext.AddOutputAsync("results", null!));

            Assert.Equal(["results", "map", "total", "results"], nodeStepTestContext.Outputs.Select(x => x.Name));
            Assert.Equal(["a", null, "b", "c"], nodeStepTestContext.Outputs.Select(x => (x.SerializableObject as PackagePort)?.Name));
            Assert.Equal("map.csv", nodeStepTestContext.Outputs[1].FileName);
            Assert.Equal("first", await File.ReadAllTextAsync(nodeStepTestContext.Outputs[1].Path!));

            using NodeStepTestContext nodeStepTestContext_File = Runtime.Testing.Create.NodeStepTestContext(packagePorts: [new PackagePort("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])]);
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepTestContext_File.AddOutputFileAsync("map", path));
            await Assert.ThrowsAsync<ArgumentException>(() => nodeStepTestContext_File.AddOutputFileAsync("map", Path.Combine("..", "map.csv")));
            Assert.Empty(nodeStepTestContext_File.Outputs);
        }

        /// <summary>
        /// Verifies that inputs are read as a step reads them: objects are new ones at every reading, another type gives null, a file is no object, and the counts can say that elements are missing.
        /// </summary>
        [Fact]
        public async Task NodeStepTestContext_Inputs()
        {
            string? path = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "POL_MZ_Warszawa-Chopina.Intl.AP.123750_IMGW.epw");
            NodeStepTestArtifact? nodeStepTestArtifact_Object = Runtime.Testing.Create.NodeStepTestArtifact([NodeStepPort("a"), NodeStepPort("b")]);
            NodeStepTestArtifact? nodeStepTestArtifact_Single = Runtime.Testing.Create.NodeStepTestArtifact([NodeStepPort("c")]);
            NodeStepTestArtifact? nodeStepTestArtifact_File = Runtime.Testing.Create.NodeStepTestArtifact(path, "application/vnd.epw");
            Assert.NotNull(nodeStepTestArtifact_Object);
            Assert.NotNull(nodeStepTestArtifact_Single);
            Assert.NotNull(nodeStepTestArtifact_File);
            Assert.Null(Runtime.Testing.Create.NodeStepTestArtifact(path + ".missing", null));
            Assert.Null(Runtime.Testing.Create.NodeStepTestArtifact([]));

            using NodeStepTestContext nodeStepTestContext = Runtime.Testing.Create.NodeStepTestContext(inputs: new Dictionary<string, NodeStepTestInput>()
            {
                ["parts"] = new NodeStepTestInput(nodeStepTestArtifact_Object, nodeStepTestArtifact_Single) { ExpectedCount = 3 },
                ["one"] = new NodeStepTestInput(nodeStepTestArtifact_Single),
                ["weather"] = new NodeStepTestInput(nodeStepTestArtifact_File),
            });

            Assert.Equal((3, 2), (nodeStepTestContext.Inputs["parts"].ExpectedCount, nodeStepTestContext.Inputs["parts"].ActualCount));
            Assert.Null(await nodeStepTestContext.Inputs["parts"].SingleAsync<PackagePort>());
            Assert.Equal(["a", "b"], (await nodeStepTestContext.Inputs["parts"].Artifacts[0].ObjectsAsync<PackagePort>())!.Select(x => x.Name));
            Assert.Null(await nodeStepTestContext.Inputs["parts"].Artifacts[0].ObjectsAsync<PackageLimits>());
            Assert.Null(await nodeStepTestContext.Inputs["parts"].Artifacts[0].OpenAsync());

            PackagePort? packagePort = await nodeStepTestContext.Inputs["one"].SingleAsync<PackagePort>();
            Assert.Equal("c", packagePort?.Name);
            Assert.NotSame(packagePort, await nodeStepTestContext.Inputs["one"].SingleAsync<PackagePort>());
            Assert.Null(await nodeStepTestContext.Inputs["one"].SingleFileAsync());

            Assert.Null(await nodeStepTestContext.Inputs["weather"].SingleAsync<ISerializableObject>());
            Assert.Equal(await File.ReadAllBytesAsync(path!), await File.ReadAllBytesAsync((await nodeStepTestContext.Inputs["weather"].SingleFileAsync())!));
            await using Stream? stream = await nodeStepTestContext.Inputs["weather"].Artifacts[0].OpenAsync();
            Assert.Equal(new FileInfo(path!).Length, stream?.Length);
            Assert.Matches("^[0-9a-f]{64}$", nodeStepTestArtifact_File.Sha256);
            Assert.Equal((Path.GetFileName(path), "application/vnd.epw"), (nodeStepTestArtifact_File.FileName, nodeStepTestArtifact_File.MediaType));
        }

        /// <summary>
        /// Verifies that the token of the test reaches the step and stops its outputs, and that reports, log lines, tools and checkpoints are kept.
        /// </summary>
        [Fact]
        public async Task NodeStepTestContext_Run()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            using NodeStepTestContext nodeStepTestContext = Runtime.Testing.Create.NodeStepTestContext(
                "{\"radius\":50}",
                packagePorts: [new PackagePort("results", NodeArtifactKind.Object, PackagePortCount.Many, null, null)],
                toolDirectories: new Dictionary<string, string>() { ["energyplus"] = "tools" },
                checkpointJson: "{\"done\":1}",
                cancellationToken: cancellationTokenSource.Token);

            Assert.Equal(("{\"radius\":50}", "tools", null), (nodeStepTestContext.ParametersJson, nodeStepTestContext.ToolDirectory("energyplus"), nodeStepTestContext.ToolDirectory("other")));

            nodeStepTestContext.Report(1, 2, "Half");
            nodeStepTestContext.Report(2);
            nodeStepTestContext.Log(NodeLogLevel.Warning, "Skipped {Count}", 3);
            Assert.Equal([(1L, 2L, "Half"), (2L, null, null)], nodeStepTestContext.Reports.Select(x => (x.Current, x.Total, x.Message)));
            NodeStepTestLog nodeStepTestLog = Assert.Single(nodeStepTestContext.Logs);
            Assert.Equal((NodeLogLevel.Warning, "Skipped {Count}"), (nodeStepTestLog.NodeLogLevel, nodeStepTestLog.Template));
            Assert.Equal([3], nodeStepTestLog.Values);

            string json_Largest = string.Concat("\"", new string('a', (256 * 1024) - 2), "\"");
            Assert.True(await nodeStepTestContext.SaveCheckpointAsync(json_Largest));
            Assert.False(await nodeStepTestContext.SaveCheckpointAsync(json_Largest + " "));
            Assert.False(await nodeStepTestContext.SaveCheckpointAsync(null));
            Assert.False(await nodeStepTestContext.SaveCheckpointAsync("{"));
            Assert.Equal(json_Largest, nodeStepTestContext.SavedCheckpointJson);

            Assert.False(nodeStepTestContext.CancellationToken.IsCancellationRequested);
            await cancellationTokenSource.CancelAsync();
            Assert.True(nodeStepTestContext.CancellationToken.IsCancellationRequested);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nodeStepTestContext.AddOutputAsync("results", NodeStepPort("a"), nodeStepTestContext.CancellationToken));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nodeStepTestContext.SaveCheckpointAsync("{\"done\":2}", nodeStepTestContext.CancellationToken));
            Assert.Equal(("{\"done\":1}", "{\"done\":2}"), (nodeStepTestContext.CheckpointJson, nodeStepTestContext.SavedCheckpointJson));
            Assert.Empty(nodeStepTestContext.Outputs);
        }

        /// <summary>
        /// Verifies the map fixture: ten values are the most, the key is the county part with the reference, and the numbers are written and read in invariant culture whatever the culture of the machine.
        /// </summary>
        [Fact]
        public void NodeStepTestMap_Csv()
        {
            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");

                NodeStepTestMap? nodeStepTestMap = Runtime.Testing.Create.NodeStepTestMap(["irradiation", "area"], [new NodeStepTestMapRow(5, "R0", 1234.5, -0.25), new NodeStepTestMapRow(6, "R0", 1E-07, 0)]);
                string? text = Runtime.Testing.Convert.ToSystem_String(nodeStepTestMap);
                Assert.Equal("countyId,reference,irradiation,area\n5,R0,1234.5,-0.25\n6,R0,1E-07,0\n", text);

                NodeStepTestMap? nodeStepTestMap_Read = Runtime.Testing.Create.NodeStepTestMap(text);
                Assert.NotNull(nodeStepTestMap_Read);
                Assert.Equal(["irradiation", "area"], nodeStepTestMap_Read.Columns);
                Assert.Equal([(5, "R0", 1234.5, -0.25), (6, "R0", 1E-07, 0)], nodeStepTestMap_Read.Rows.Select(x => (x.CountyId, x.Reference, x.Values[0], x.Values[1])));

                Assert.Null(Runtime.Testing.Create.NodeStepTestMap("countyId,reference,irradiation\n5,R0,1234,5\n"));
                Assert.Null(Runtime.Testing.Create.NodeStepTestMap("countyId,reference,irradiation\n5,R0,NaN\n"));
                Assert.Null(Runtime.Testing.Create.NodeStepTestMap("reference,countyId,irradiation\nR0,5,1\n"));
                Assert.Null(Runtime.Testing.Create.NodeStepTestMap("countyId,reference,irradiation\n5,R0,1\n5,R0,2\n"));
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }

            List<string> columns = [.. Enumerable.Range(1, 11).Select(x => string.Concat("value", x.ToString(CultureInfo.InvariantCulture)))];
            NodeStepTestMap? nodeStepTestMap_Limit = Runtime.Testing.Create.NodeStepTestMap(columns.Take(10), [new NodeStepTestMapRow(5, "R0", Enumerable.Range(0, 10).Select(x => (double)x))]);
            Assert.Equal(10, Runtime.Testing.Create.NodeStepTestMap(Runtime.Testing.Convert.ToSystem_String(nodeStepTestMap_Limit))?.Rows[0].Values.Count);
            Assert.Null(Runtime.Testing.Create.NodeStepTestMap(columns, []));
            Assert.Null(Runtime.Testing.Create.NodeStepTestMap([], []));
            Assert.Null(Runtime.Testing.Create.NodeStepTestMap(["a", "a"], []));
            Assert.Null(Runtime.Testing.Create.NodeStepTestMap(["a"], [new NodeStepTestMapRow(5, "R0", 1, 2)]));
        }

        private static PackagePort NodeStepPort(string name)
        {
            return new PackagePort(name, NodeArtifactKind.File, PackagePortCount.One, null, null);
        }
    }
}
