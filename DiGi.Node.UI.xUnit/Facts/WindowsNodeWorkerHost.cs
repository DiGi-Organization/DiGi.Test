using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Interfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the whole way from the server into the sandbox: two jobs at once load their own version of one library, a native library loads, and a library that is missing ends the job with its name.
        /// </summary>
        [MediumFact]
        public async Task WindowsNodeWorkerHost_Loads()
        {
            using SandboxHarness sandboxHarness = new();
            using PackageHarness packageHarness = new();
            using WindowsNodeWorkerHost windowsNodeWorkerHost = new(sandboxHarness.Launcher, packageHarness.Cache(), 90, "1.0.0");
            byte[] bytes_Native = File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "version.dll"));

            NodeWorkerOutcome?[] nodeWorkerOutcomes = await Task.WhenAll(
                runAsync("load", NodeSandboxMode.Lpac, ("lib/Facts.Dependency.dll", Dependency(new Version(1, 0, 0, 0)))),
                runAsync("load", NodeSandboxMode.AppContainer, ("lib/Facts.Dependency.dll", Dependency(new Version(2, 0, 0, 0)))),
                runAsync("load", NodeSandboxMode.Lpac),
                runAsync("native", NodeSandboxMode.Lpac, ("runtimes/win-x64/native/facts_native.dll", bytes_Native)));

            Assert.Equal("1.0.0.0", (string?)JsonNode.Parse(nodeWorkerOutcomes[0]!.ResultJson!)!["version"]);
            Assert.Equal("2.0.0.0", (string?)JsonNode.Parse(nodeWorkerOutcomes[1]!.ResultJson!)!["version"]);
            Assert.Equal(NodeOutboxKind.Fail, nodeWorkerOutcomes[2]!.Kind);
            Assert.Contains("Facts.Dependency", nodeWorkerOutcomes[2]!.Message, StringComparison.Ordinal);
            Assert.True((bool?)JsonNode.Parse(nodeWorkerOutcomes[3]!.ResultJson!)!["found"]);

            async Task<NodeWorkerOutcome?> runAsync(string action, NodeSandboxMode nodeSandboxMode, params (string Path, byte[] Bytes)[] files)
            {
                NodeJobClaimResult nodeJobClaimResult = Claim(packageHarness, action, PackageKind.Task, nodeSandboxMode, files);
                string directory = Directory.CreateDirectory(Path.Combine(sandboxHarness.DirectoryPath, "jobs", nodeJobClaimResult.JobId.ToString("D"))).FullName;
                NodeWorkerOutcome? result = await windowsNodeWorkerHost.PrepareAsync(nodeJobClaimResult, directory);
                if (result is not null)
                {
                    return result;
                }

                using INodeWorker? nodeWorker = await windowsNodeWorkerHost.StartAsync(nodeJobClaimResult, directory, null);
                return await EndAsync(Assert.IsType<WindowsNodeWorker>(nodeWorker));
            }
        }

        /// <summary>
        /// Verifies that a signed package this version cannot run is refused, that a job that was not prepared does not start, and that the host lets no job be claimed before the self-check exists.
        /// </summary>
        [Fact]
        public async Task WindowsNodeWorkerHost_Refuses()
        {
            using SandboxHarness sandboxHarness = new();
            using PackageHarness packageHarness = new();
            using WindowsNodeWorkerHost windowsNodeWorkerHost = new(sandboxHarness.Launcher, packageHarness.Cache(), 90, "1.0.0");

            NodeJobClaimResult nodeJobClaimResult = Claim(packageHarness, "sum", PackageKind.Step, NodeSandboxMode.Lpac);
            NodeWorkerOutcome? nodeWorkerOutcome = await windowsNodeWorkerHost.PrepareAsync(nodeJobClaimResult, sandboxHarness.DirectoryPath);

            Assert.Equal(NodeJobReason.PackageRejected, nodeWorkerOutcome?.Reason);
            Assert.Contains("steps", nodeWorkerOutcome!.Message, StringComparison.Ordinal);
            Assert.Null(await windowsNodeWorkerHost.StartAsync(nodeJobClaimResult, sandboxHarness.DirectoryPath, null));
            Assert.Null(windowsNodeWorkerHost.SandboxOk);
        }

        /// <summary>
        /// Against the real routes: the tray claims a job, continues the download of its package, runs it in a sandbox and delivers its result.
        /// </summary>
        [MediumSkippableFact]
        public async Task WindowsNodeWorkerHost_RunsAJobOfTheServer()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;

            using SandboxHarness sandboxHarness = new();
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            (string Path, byte[] Bytes)[] files = [("lib/Task.dll", File.ReadAllBytes(typeof(NodeSandboxTask).Assembly.Location))];
            byte[] bytes_Manifest = PackageHarness.Manifest(files, type: typeof(NodeSandboxTask).FullName, name: "UIHostFact" + Guid.NewGuid().ToString("N")).ToSystem_Bytes()!;
            byte[] bytes_Package = PackageZip(bytes_Manifest, files);

            // The start of the package is there from an earlier try, so the server has to send only the rest.
            string directory = Directory.CreateDirectory(Path.Combine(nodeServerFixture.DirectoryPath, "packages")).FullName;
            File.WriteAllBytes(Path.Combine(directory, PackageHash(bytes_Package) + ".partial"), bytes_Package[..1000]);

            Guid jobId = await nodeServerFixture.OfferJobAsync(nodeId, bytes_Manifest, eCDsa.SignData(bytes_Manifest, HashAlgorithmName.SHA256), bytes_Package, "{\"do\":\"sum\",\"values\":[1,2]}");

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            List<string?> ranges = [];
            nodeFaultHandler.Override = (x, _) =>
            {
                ranges.Add(x.Headers.Range?.ToString());
                return null;
            };

            WindowsNodeWorkerHost? windowsNodeWorkerHost = null;
            try
            {
                await using NodeServerTray nodeServerTray = NodeServerTray.Start(nodeServerFixture, x =>
                {
                    NodePackageCache nodePackageCache = new(nodeServerFixture.DirectoryPath, new NodeJobChannel(x, nodeWebAPIClient), [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))], () => new NodeSettingOptions() { MinFreeDiskGiB = 0 });
                    windowsNodeWorkerHost = new WindowsNodeWorkerHost(sandboxHarness.Launcher, nodePackageCache, 90, "1.0.0");
                    return new CheckedNodeWorkerHost(windowsNodeWorkerHost);
                });

                await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Succeeded);
            }
            finally
            {
                windowsNodeWorkerHost?.Dispose();
            }

            Assert.Equal([null, "bytes=1000-"], ranges);
            Assert.Equal(3, System.Convert.ToInt32(await nodeServerFixture.ScalarAsync($"SELECT (result->>'sum')::int FROM node.job WHERE id = '{jobId}'"), System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// A host whose self-check has passed.
        /// </summary>
        // TODO [NodeCanary]: remove once the host has its self-check (stage 4 of DiGi-Organization/DiGi.Node#8).
        private sealed class CheckedNodeWorkerHost : INodeWorkerHost
        {
            private readonly INodeWorkerHost nodeWorkerHost;

            public CheckedNodeWorkerHost(INodeWorkerHost nodeWorkerHost)
            {
                this.nodeWorkerHost = nodeWorkerHost;
            }

            public int? RuntimeApi => nodeWorkerHost.RuntimeApi;

            public bool? SandboxOk => true;

            public string? WorkerVersion => nodeWorkerHost.WorkerVersion;

            public void DeleteLeftoverProfiles()
            {
                nodeWorkerHost.DeleteLeftoverProfiles();
            }

            public Task<NodeWorkerOutcome?> PrepareAsync(NodeJobClaimResult nodeJobClaimResult, string jobDirectory, CancellationToken cancellationToken = default)
            {
                return nodeWorkerHost.PrepareAsync(nodeJobClaimResult, jobDirectory, cancellationToken);
            }

            public void SetCpuPercent(int cpuPercent)
            {
                nodeWorkerHost.SetCpuPercent(cpuPercent);
            }

            public Task<INodeWorker?> StartAsync(NodeJobClaimResult nodeJobClaimResult, string jobDirectory, string? checkpointJson, CancellationToken cancellationToken = default)
            {
                return nodeWorkerHost.StartAsync(nodeJobClaimResult, jobDirectory, checkpointJson, cancellationToken);
            }
        }

        private static NodeJobClaimResult Claim(PackageHarness packageHarness, string action, PackageKind packageKind, NodeSandboxMode nodeSandboxMode, params (string Path, byte[] Bytes)[] files)
        {
            (string Path, byte[] Bytes)[] files_All = [("lib/Task.dll", File.ReadAllBytes(typeof(NodeSandboxTask).Assembly.Location)), .. files];
            NodePackageReference nodePackageReference = packageHarness.Offer(PackageHarness.Manifest(files_All, packageKind: packageKind, nodeSandboxMode: nodeSandboxMode, type: typeof(NodeSandboxTask).FullName), files_All);
            return new NodeJobClaimResult(Guid.NewGuid(), Guid.NewGuid(), 120, 0, 0, null, null, 0, 1, nodePackageReference, new JsonObject() { ["do"] = action }.ToJsonString(), null, null, null, null, new NodeJobLimits(5, 256, null, null), new NodeJobReservation(1, 256, 1, 1));
        }

        // A library with nothing in it but its name and version.
        private static byte[] Dependency(Version version)
        {
            PersistedAssemblyBuilder persistedAssemblyBuilder = new(new AssemblyName("Facts.Dependency") { Version = version }, typeof(object).Assembly);
            persistedAssemblyBuilder.DefineDynamicModule("Facts.Dependency").DefineType("Facts.Empty", TypeAttributes.Public).CreateType();
            using MemoryStream memoryStream = new();
            persistedAssemblyBuilder.Save(memoryStream);
            return memoryStream.ToArray();
        }
    }
}
