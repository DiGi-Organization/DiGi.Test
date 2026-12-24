using DiGi.Core.Interfaces;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the solar package runs in the LPAC sandbox with only the assemblies it brings: it solves a real building, and both outputs are collected (DiGi.Node#14).
        /// </summary>
        [MediumFact]
        public async Task SolarPackage_RunsInLpac()
        {
            using SandboxHarness sandboxHarness = new();
            string directory_Cache = Path.GetDirectoryName(sandboxHarness.PackagePath)!;
            Dictionary<string, string> paths = [];
            foreach (string path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Node.Packages.Solar", "bin"), "*.dll").Where(x => Path.GetFileName(x) != "DiGi.Node.Runtime.dll"))
            {
                // Named by a number, as the cache of the tray names a file by its hash.
                string path_Cache = Path.Combine(directory_Cache, $"{paths.Count}.dll");
                File.Copy(path, path_Cache);
                paths[$"lib/{Path.GetFileName(path)}"] = path_Cache;
            }

            Guid jobId = Guid.NewGuid();
            string directory = Path.Combine(sandboxHarness.DirectoryPath, "jobs", jobId.ToString("D"));
            string directory_Inputs = Directory.CreateDirectory(Path.Combine(directory, "inputs")).FullName;
            List<NodeStepRequestInput> nodeStepRequestInputs = [];
            Dictionary<string, IReadOnlyList<string>> inputPaths = [];
            foreach (string name in new string[] { "tile", "weather" })
            {
                string path = Path.Combine(directory_Inputs, nodeStepRequestInputs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                await File.WriteAllTextAsync(path, Packages.Solar.xUnit.Create.InputJson(name));
                nodeStepRequestInputs.Add(new NodeStepRequestInput(name, NodeArtifactKind.Object, 1, 1, [new string('a', 64)], null, null));
                inputPaths[name] = [path];
            }

            PackageManifest packageManifest = new(
                "digi.solar.buildingradiation",
                "0.1.0",
                PackageTrust.System,
                PackageKind.Step,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("DiGi.Node.Packages.Solar.dll", "DiGi.Node.Packages.Solar.Classes.SolveStep"),
                null,
                NodeSandboxMode.Lpac,
                "{}",
                paths.Keys.Select(x => new PackageFile(x, new string('0', 64), 1)),
                new PackageExecution(true, true, 5, false),
                null,
                new PackageResources(1, 0, 1),
                new PackageLimits(60, 4096, null, 64),
                packagePorts_Input: [new PackagePort("tile", NodeArtifactKind.Object, PackagePortCount.One, ["DiGi.GIS.PostgreSQL.Solar.Classes.BuildingSolarRadiationTile"], null), new PackagePort("weather", NodeArtifactKind.Object, PackagePortCount.One, ["DiGi.EPW.Classes.EPWFile"], null)],
                packagePorts_Output: [new PackagePort("results", NodeArtifactKind.Object, PackagePortCount.One, ["DiGi.GIS.PostgreSQL.Solar.Classes.BuildingSolarRadiationTileResult"], null), new PackagePort("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])],
                typeNames: ["DiGi.GIS.PostgreSQL.Solar.Classes.BuildingSolarRadiationTileResult", "DiGi.GIS.Classes.BuildingSolarRadiationResult", "DiGi.GIS.Classes.SurfaceSolarRadiation", "DiGi.Geometry.Spatial.Classes.Vector3D"]);

            string directory_Outputs = new NodeOutboxStore(sandboxHarness.DirectoryPath).OutputDirectory(jobId);
            using WindowsNodeWorker windowsNodeWorker = sandboxHarness.Launcher.Start(new NodeWorkerStart()
            {
                JobId = jobId,
                JobDirectory = directory,
                PackageManifest = packageManifest,
                NodeOutputCollector = new NodeOutputCollector(packageManifest, directory_Outputs),
                Paths = paths,
                InputPaths = inputPaths,
                InputJson = Core.Convert.ToSystem_String((ISerializableObject)new NodeStepRequest("{\"countyIds\":[5],\"radii\":[0]}", nodeStepRequestInputs)),
                MemoryMiB = 4096,
                Threads = 2,
            }) ?? throw new InvalidOperationException("The worker did not start.");

            NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);

            Assert.True(nodeWorkerOutcome.Kind == NodeOutboxKind.Complete, $"{nodeWorkerOutcome.Reason} {nodeWorkerOutcome.ErrorType}: {nodeWorkerOutcome.Message}");
            Assert.True((int?)JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!["solved"] == 1, nodeWorkerOutcome.ResultJson);
            Assert.Equal(["results", "map"], nodeWorkerOutcome.Outputs!.Select(x => x.Name));
            string[] lines = Encoding.UTF8.GetString(CollectContent(directory_Outputs, 1, 1)).Split('\n');
            Assert.Equal(("countyId,reference,annualIrradiation", ""), (lines[0], lines[2]));
            Assert.StartsWith("5,R0,", lines[1], StringComparison.Ordinal);
        }
    }
}
