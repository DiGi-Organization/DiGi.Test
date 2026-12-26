using DiGi.EPW.Classes;
using DiGi.GIS.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Packages.Solar.Classes;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Interfaces;
using DiGi.Node.WebAPI.xUnit;
using DiGi.PostgreSQL.Classes;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ServerFacts = DiGi.Node.WebAPI.xUnit.Facts;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Runs the committed solar system workflow (DiGi.Node, <c>files/workflows</c>) from the request of the user to the stored results (DiGi.Node#15): the server cuts the tiles and picks the weather from the GIS test databases, a paired machine claims every solve job, runs the solar package in the LPAC sandbox and uploads its outputs, and the server stores the results. What is stored is what the shared solve gives for the same tiles.
        /// <para>The package is the one built in DiGi.Node.Packages.Solar, described by its NodePackage.json and signed with a key of this run. Nothing of a host is read or written.</para>
        /// <para>Long test: runs when DIGI_TEST_MAX_DURATION is Long.</para>
        /// </summary>
        [LongSkippableFact]
        public async Task NodeSolarWorkflow_StartToFinish()
        {
            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = ServerFacts.GISTestConnectionDatas();

            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            PackageKey packageKey = new("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()));
            (PackageManifest packageManifest, (string Path, byte[] Bytes)[] files) = SolarPackage();
            byte[] bytes_Manifest = packageManifest.ToSystem_Bytes()!;

            NodeWorkflow nodeWorkflow = Assert.Single(Core.Convert.ToDiGi<NodeWorkflow>(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Definitions", "solar.buildingradiation.json")))!);
            Assert.Equal(packageManifest.Version, nodeWorkflow.Steps!.Single(x => x.PackageName == packageManifest.Name).PackageVersion);
            if (Directory.Exists(ServerFacts.workflowsDirectory))
            {
                Directory.Delete(ServerFacts.workflowsDirectory, true);
            }

            Directory.CreateDirectory(ServerFacts.workflowsDirectory);
            ServerFacts.WriteWorkflowDefinition("solar.json", eCDsa, nodeWorkflow);

            // The converters the extension gis registers on the deployed service.
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync(nodeAdminConfiguration: new(false, null, [packageKey]), action_Services: x =>
            {
                x.AddSingleton(new Building2DPostgreSQLConverter(connectionData_Main));
                x.AddSingleton(new BuildingModelPostgreSQLConverter(connectionData_Storage, DiGi.Analytical.Building.Enums.BuildingModelDetailLevel.Component));
                x.AddSingleton(new BuildingSolarRadiationPostgreSQLConverter(connectionData_Storage));
                x.AddSingleton(new EPWFilePostgreSQLConverter(connectionData_Main));
            });
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);

            WindowsNodeWorkerHost? windowsNodeWorkerHost = null;
            try
            {
                ServerFacts.GISScratch gISScratch = await ServerFacts.SeedGISScratchAsync(connectionData_Main, connectionData_Storage);
                Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;

                // The run form sends a workflow to any of the machines of the account.
                await nodeServerFixture.AgeMachineAsync(nodeId);
                await nodeServerFixture.PublishPackageAsync(packageManifest, bytes_Manifest, eCDsa.SignData(bytes_Manifest, HashAlgorithmName.SHA256), PackageZip(bytes_Manifest, files));

                using SandboxHarness sandboxHarness = new();
                (NodeWebAPIClient nodeWebAPIClient, _) = nodeServerFixture.Client();
                await using NodeServerTray nodeServerTray = NodeServerTray.Start(nodeServerFixture, x =>
                {
                    NodeSettingOptions nodeSettingOptions = new() { MinFreeDiskGiB = 0 };
                    NodePackageCache nodePackageCache = new(nodeServerFixture.DirectoryPath, new NodeJobChannel(x, nodeWebAPIClient), [packageKey], () => nodeSettingOptions);
                    windowsNodeWorkerHost = new WindowsNodeWorkerHost(sandboxHarness.Launcher, nodePackageCache, new NodeArtifactCache(nodeServerFixture.DirectoryPath, nodeWebAPIClient, () => nodeSettingOptions), Canary(sandboxHarness), CanarySourcePath, 90, "1.0.0") { NodeOutboxStore = new NodeOutboxStore(nodeServerFixture.DirectoryPath) };
                    return new UnprovenSandboxNodeWorkerHost(windowsNodeWorkerHost);
                });
                nodeServerTray.NodeJobManager.ActivityChanged += (_, _) => nodeServerTray.NodeHeartbeatLoop.Signal();

                // What the run form sends when only the county is chosen.
                Guid workflowId = await nodeServerFixture.StartWorkflowAsync(nodeWorkflow.Name!, nodeWorkflow.Version!, $"{{\"countyIds\":[{gISScratch.CountyId_A}]}}");
                await UntilWorkflowSucceededAsync(nodeServerFixture, nodeServerTray, workflowId);

                List<string> sha256s_Tile = [.. ((string)(await nodeServerFixture.ScalarAsync($"SELECT string_agg(x, ',') FROM node.workflow_step, jsonb_array_elements_text(outputs -> 'tiles') x WHERE workflow_id = '{workflowId}' AND step_id = 'tiles'"))!).Split(',')];
                string sha256_Weather = (string)(await nodeServerFixture.ScalarAsync($"SELECT outputs -> 'weather' ->> 0 FROM node.workflow_step WHERE workflow_id = '{workflowId}' AND step_id = 'weather'"))!;

                // R2 is 400 m from R0 and R1, so it lies in a tile of its own: two tiles, a solve job of the machine for each, and two outputs of every job.
                Assert.Equal(2, sha256s_Tile.Count);
                Assert.Equal(2L, await nodeServerFixture.ScalarAsync($"SELECT count(*) FROM node.job WHERE workflow_id = '{workflowId}' AND step_id = 'solve' AND status = {(int)NodeJobStatus.Succeeded} AND claimed_node_id = '{nodeId}' AND cardinality(output_artifacts) = 2"));
                Assert.Equal(0L, await nodeServerFixture.ScalarAsync($"SELECT count(*) FROM node.event WHERE workflow_id = '{workflowId}' AND type = {(int)NodeEventType.ResultsKeptPrivate}"));

                EPWFile ePWFile = ServerFacts.ReadArtifact<EPWFile>(sha256_Weather);
                List<BuildingSolarRadiationTile> buildingSolarRadiationTiles = [.. sha256s_Tile.Select(ServerFacts.ReadArtifact<BuildingSolarRadiationTile>)];
                double[] radii = [0, 50, 100];
                List<BuildingSolarRadiationResult> buildingSolarRadiationResults = [.. buildingSolarRadiationTiles.SelectMany(x => x.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0, 50, 100] })!.BuildingSolarRadiationResults!)];

                // R0, R1 and R2 at every radius. M has no model, and B1 and C1 belong to other county parts.
                string[] references = [.. new[] { "R0", "R1", "R2" }.Select(x => $"{ServerFacts.gISScratch}-{x}")];
                Assert.Equal(references.Length * radii.Length, buildingSolarRadiationResults.Count);

                foreach (double radius in radii)
                {
                    List<BuildingSolarRadiationResult> buildingSolarRadiationResults_Stored = (await new BuildingSolarRadiationPostgreSQLConverter(connectionData_Storage).GetItemsByReferencesAsync(references, gISScratch.CountyId_A, radius: radius, includeShadingFactors: true))!;
                    Assert.Equal(references, buildingSolarRadiationResults_Stored.Select(x => x.Reference!).Order(StringComparer.Ordinal));
                    foreach (BuildingSolarRadiationResult buildingSolarRadiationResult_Stored in buildingSolarRadiationResults_Stored)
                    {
                        BuildingSolarRadiationResult buildingSolarRadiationResult = buildingSolarRadiationResults.Single(x => x.Reference == buildingSolarRadiationResult_Stored.Reference && x.Radius == radius);
                        Assert.NotEmpty(buildingSolarRadiationResult_Stored.SurfaceSolarRadiations!);
                        Assert.Equal(
                            buildingSolarRadiationResult.SurfaceSolarRadiations!.Select(x => Core.Convert.ToSystem_String(x)).Order(StringComparer.Ordinal),
                            buildingSolarRadiationResult_Stored.SurfaceSolarRadiations!.Select(x => Core.Convert.ToSystem_String(x)).Order(StringComparer.Ordinal));
                        Assert.Equal((nodeServerFixture.User.Email, 1), (buildingSolarRadiationResult_Stored.UserEmail, buildingSolarRadiationResult_Stored.SolverVersion));
                    }
                }
            }
            finally
            {
                windowsNodeWorkerHost?.Dispose();
                await ServerFacts.CleanGISScratchAsync(connectionData_Main, connectionData_Storage);
                Directory.Delete(ServerFacts.workflowsDirectory, true);
            }
        }

        // The solar package as it is built: every library of its bin but the runtime the worker brings, what its NodePackage.json says, and the serializable types of its DiGi assemblies, as PublishNodePackage.ps1 lists them.
        private static (PackageManifest PackageManifest, (string Path, byte[] Bytes)[] Files) SolarPackage()
        {
            string directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Node.Packages.Solar"));
            string[] paths = [.. Directory.GetFiles(Path.Combine(directory, "bin"), "*.dll").Where(x => Path.GetFileName(x) != "DiGi.Node.Runtime.dll").Order(StringComparer.Ordinal)];
            (string Path, byte[] Bytes)[] files = [.. paths.Select(x => ($"lib/{Path.GetFileName(x)}", File.ReadAllBytes(x)))];
            JsonNode jsonNode = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "DiGi.Node.Packages.Solar", "NodePackage.json")))!;
            JsonNode jsonNode_EntryPoint = jsonNode["EntryPoint"]!;
            JsonNode jsonNode_Execution = jsonNode["Execution"]!;
            JsonNode jsonNode_Requirement = jsonNode["Requirements"]!["Minimum"]!;
            JsonNode jsonNode_Resources = jsonNode["Resources"]!;
            JsonNode jsonNode_Limits = jsonNode["Limits"]!;
            JsonNode jsonNode_Map = jsonNode["Map"]!;
            IEnumerable<Assembly> assemblies = paths.Where(x => Path.GetFileName(x).StartsWith("DiGi.", StringComparison.Ordinal)).Select(x => Assembly.Load(AssemblyName.GetAssemblyName(x)));

            PackageManifest result = new(
                (string)jsonNode["Name"]!,
                typeof(SolveStep).Assembly.GetName().Version!.ToString(3),
                PackageTrust.System,
                Enum.Parse<PackageKind>((string)jsonNode["Kind"]!),
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint((string)jsonNode_EntryPoint["Assembly"]!, (string)jsonNode_EntryPoint["Type"]!),
                null,
                Enum.Parse<NodeSandboxMode>((string)jsonNode["Sandbox"]!),
                jsonNode["Parameters"]!.ToJsonString(),
                files.Select(x => new PackageFile(x.Path, PackageHash(x.Bytes), x.Bytes.Length)),
                new PackageExecution((bool)jsonNode_Execution["Idempotent"]!, (bool)jsonNode_Execution["Deterministic"]!, (int)jsonNode_Execution["MaxAttempts"]!, (bool)jsonNode_Execution["Checkpoints"]!),
                new PackageRequirements(new MachineRequirement((int?)jsonNode_Requirement["LogicalProcessors"], (int?)jsonNode_Requirement["MemoryMiB"], (int?)jsonNode_Requirement["FreeDiskGiB"], null, null, null, null, null), null),
                new PackageResources((int?)jsonNode_Resources["MinThreads"], (int?)jsonNode_Resources["PreferredThreads"], (int?)jsonNode_Resources["Processes"]),
                new PackageLimits((int?)jsonNode_Limits["WallClockMinutes"], (int?)jsonNode_Limits["MemoryMiB"], null, (int?)jsonNode_Limits["OutputMiB"]),
                (int?)jsonNode["SolverVersion"],
                Ports("Inputs"),
                Ports("Outputs"),
                null,
                DiGi.Node.Query.SerializableTypeNames(assemblies),
                new PackageMap((string)jsonNode_Map["Output"]!, jsonNode_Map["Values"]!.AsArray().Select(x => new PackageMapValue((string)x!["Column"]!, (string)x["Label"]!, (string?)x["Unit"], Enum.Parse<PackageMapScale>((string)x["Scale"]!)))));

            Assert.Null(DiGi.Node.Query.RejectionMessage(result));
            return (result, files);

            IEnumerable<PackagePort> Ports(string name)
            {
                return [.. jsonNode[name]!.AsArray().Select(x => new PackagePort((string)x!["Name"]!, Enum.Parse<NodeArtifactKind>((string)x["Kind"]!), Enum.Parse<PackagePortCount>((string)x["Count"]!), x["Types"]?.AsArray().Select(y => (string)y!), x["MediaTypes"]?.AsArray().Select(y => (string)y!)))];
            }
        }

        // Waits for the workflow to end, and says what each step and job did when it does not end well.
        private static async Task UntilWorkflowSucceededAsync(NodeServerFixture nodeServerFixture, NodeServerTray nodeServerTray, Guid workflowId)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            NodeWorkflowStatus nodeWorkflowStatus;
            while (true)
            {
                nodeWorkflowStatus = (NodeWorkflowStatus)System.Convert.ToInt32(await nodeServerFixture.ScalarAsync($"SELECT status FROM node.workflow WHERE id = '{workflowId}'"), System.Globalization.CultureInfo.InvariantCulture);
                if (nodeWorkflowStatus != NodeWorkflowStatus.Running || stopwatch.Elapsed > TimeSpan.FromMinutes(3))
                {
                    break;
                }

                // The heartbeat of this tray goes only when signaled, and a new job is learned from its answer.
                nodeServerTray.NodeHeartbeatLoop.Signal();
                await Task.Delay(500);
            }

            if (nodeWorkflowStatus != NodeWorkflowStatus.Succeeded)
            {
                object? steps = await nodeServerFixture.ScalarAsync($"SELECT string_agg(concat_ws(' ', step_id, 'status', status, to_jsonb(s) - 'outputs'), E'\\n') FROM node.workflow_step s WHERE workflow_id = '{workflowId}'");
                object? jobs = await nodeServerFixture.ScalarAsync($"SELECT string_agg(concat_ws(' ', step_id, 'status', status, 'reason', reason, error_type, error_message), E'\\n') FROM node.job WHERE workflow_id = '{workflowId}'");
                object? node = await nodeServerFixture.ScalarAsync($"SELECT concat_ws(' ', 'sandbox_ok', sandbox_ok, 'os_build', os_build, 'specification', specification IS NOT NULL, 'runtime_api', runtime_api, 'budget', budget_threads, budget_memory_mib, budget_disk_gib, 'free', memory_mib, free_disk_gib) FROM node.node WHERE user_id = {nodeServerFixture.User.UserId}");
                Assert.Fail($"The workflow ended as {nodeWorkflowStatus} after {stopwatch.Elapsed.TotalSeconds:0} s.\n{steps}\n{jobs}\n{node}");
            }
        }

        /// <summary>
        /// The worker host of the tray, taking a self-check that could not be judged as passed: a locked screen keeps the clipboard from being proven. A failed check still stops every job, and the self-check has facts of its own.
        /// </summary>
        private sealed class UnprovenSandboxNodeWorkerHost : INodeWorkerHost
        {
            private readonly INodeWorkerHost nodeWorkerHost;

            private bool isChecked;

            public UnprovenSandboxNodeWorkerHost(INodeWorkerHost nodeWorkerHost)
            {
                this.nodeWorkerHost = nodeWorkerHost;
            }

            public int? RuntimeApi => nodeWorkerHost.RuntimeApi;

            public bool? SandboxOk => isChecked ? nodeWorkerHost.SandboxOk ?? true : null;

            public string? WorkerVersion => nodeWorkerHost.WorkerVersion;

            public int? SpeedSingle
            {
                get => nodeWorkerHost.SpeedSingle;
                set => nodeWorkerHost.SpeedSingle = value;
            }

            public Task<BenchmarkSpecification?> MeasureAsync(int threads, CancellationToken cancellationToken = default) => nodeWorkerHost.MeasureAsync(threads, cancellationToken);

            public async Task CheckSandboxAsync(CancellationToken cancellationToken = default)
            {
                await nodeWorkerHost.CheckSandboxAsync(cancellationToken);
                isChecked = true;
            }

            public void DeleteLeftoverProfiles() => nodeWorkerHost.DeleteLeftoverProfiles();

            public void Sweep() => nodeWorkerHost.Sweep();

            public Task<NodeWorkerOutcome?> PrepareAsync(NodeJobClaimResult nodeJobClaimResult, string jobDirectory, NodeJobToken nodeJobToken, CancellationToken cancellationToken = default) => nodeWorkerHost.PrepareAsync(nodeJobClaimResult, jobDirectory, nodeJobToken, cancellationToken);

            public void SetCpuPercent(int cpuPercent) => nodeWorkerHost.SetCpuPercent(cpuPercent);

            public Task<INodeWorker?> StartAsync(NodeJobClaimResult nodeJobClaimResult, string jobDirectory, string? checkpointJson, CancellationToken cancellationToken = default) => nodeWorkerHost.StartAsync(nodeJobClaimResult, jobDirectory, checkpointJson, cancellationToken);
        }
    }
}
