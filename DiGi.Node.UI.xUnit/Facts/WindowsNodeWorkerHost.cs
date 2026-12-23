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
            using WindowsNodeWorkerHost windowsNodeWorkerHost = WorkerHost(sandboxHarness, packageHarness.Cache());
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
                NodeWorkerOutcome? result = await windowsNodeWorkerHost.PrepareAsync(nodeJobClaimResult, directory, new NodeJobToken(null));
                if (result is not null)
                {
                    return result;
                }

                using INodeWorker? nodeWorker = await windowsNodeWorkerHost.StartAsync(nodeJobClaimResult, directory, null);
                return await EndAsync(Assert.IsType<WindowsNodeWorker>(nodeWorker));
            }
        }

        /// <summary>
        /// Verifies that a signed package this version cannot run is refused, that a job that was not prepared does not start, and that the sandbox counts as unchecked until the self-check ran and as failed when its package is missing.
        /// </summary>
        [Fact]
        public async Task WindowsNodeWorkerHost_Refuses()
        {
            using SandboxHarness sandboxHarness = new();
            using PackageHarness packageHarness = new();
            using WindowsNodeWorkerHost windowsNodeWorkerHost = WorkerHost(sandboxHarness, packageHarness.Cache());

            // The server allows the job more memory than the signed package does.
            NodeJobClaimResult nodeJobClaimResult_Offered = Claim(packageHarness, "sum", PackageKind.Task, NodeSandboxMode.Lpac);
            NodeJobClaimResult nodeJobClaimResult = new(Guid.NewGuid(), Guid.NewGuid(), 120, 0, 0, null, null, 0, 1, nodeJobClaimResult_Offered.Package, "{}", null, null, null, null, new NodeJobLimits(5, 1024 * 1024, null, null), null);
            NodeWorkerOutcome? nodeWorkerOutcome = await windowsNodeWorkerHost.PrepareAsync(nodeJobClaimResult, sandboxHarness.DirectoryPath, new NodeJobToken(null));

            Assert.Equal(NodeJobReason.PackageRejected, nodeWorkerOutcome?.Reason);
            Assert.Contains("memory limit of the job", nodeWorkerOutcome!.Message, StringComparison.Ordinal);
            Assert.Null(await windowsNodeWorkerHost.StartAsync(nodeJobClaimResult, sandboxHarness.DirectoryPath, null));
            Assert.Null(windowsNodeWorkerHost.SandboxOk);

            using WindowsNodeWorkerHost windowsNodeWorkerHost_Missing = WorkerHost(sandboxHarness, packageHarness.Cache(), Path.Combine(sandboxHarness.DirectoryPath, "missing.dll"));
            await windowsNodeWorkerHost_Missing.CheckSandboxAsync();
            Assert.False(windowsNodeWorkerHost_Missing.SandboxOk);
        }

        /// <summary>
        /// Verifies that the host puts the package of the self-check into the cache, where sandboxes read it, runs the self-check from there and says that the sandbox is in order; a second time finds the package in place.
        /// </summary>
        [MediumSkippableFact]
        public async Task WindowsNodeWorkerHost_ChecksTheSandbox()
        {
            using SandboxHarness sandboxHarness = new();
            using PackageHarness packageHarness = new();
            string path = await packageHarness.Cache().AddAsync(CanarySourcePath, sandboxHarness.Launcher.CapabilitySid!) ?? string.Empty;
            Assert.StartsWith(packageHarness.FilesPath, path, StringComparison.Ordinal);

            NodeCanaryResult nodeCanaryResult = await CanaryAsync(sandboxHarness, path: path);
            Assert.Empty(nodeCanaryResult.Failures);
            Skip.If(nodeCanaryResult.Unproven.Count > 0, string.Join("; ", nodeCanaryResult.Unproven));

            using WindowsNodeWorkerHost windowsNodeWorkerHost = WorkerHost(sandboxHarness, packageHarness.Cache());
            await windowsNodeWorkerHost.CheckSandboxAsync();
            Assert.True(windowsNodeWorkerHost.SandboxOk);
        }

        /// <summary>
        /// Against the real routes: the tray checks its sandbox, claims a job, continues the download of its package, runs it there and delivers its result.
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
                    windowsNodeWorkerHost = WorkerHost(sandboxHarness, nodePackageCache);
                    return windowsNodeWorkerHost;
                });

                // As in the tray: the server hears at once that the sandbox passed, and offers the job only then.
                nodeServerTray.NodeJobManager.ActivityChanged += (_, _) => nodeServerTray.NodeHeartbeatLoop.Signal();

                await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Succeeded);
            }
            finally
            {
                windowsNodeWorkerHost?.Dispose();
            }

            Assert.Equal([null, "bytes=1000-"], ranges);
            Assert.Equal(3, System.Convert.ToInt32(await nodeServerFixture.ScalarAsync($"SELECT (result->>'sum')::int FROM node.job WHERE id = '{jobId}'"), System.Globalization.CultureInfo.InvariantCulture));
        }

        private static WindowsNodeWorkerHost WorkerHost(SandboxHarness sandboxHarness, NodePackageCache nodePackageCache, string? path_Canary = null)
        {
            return new WindowsNodeWorkerHost(sandboxHarness.Launcher, nodePackageCache, new NodeArtifactCache(sandboxHarness.DirectoryPath, ClientOf(new StubNodeHandler((_, _) => throw new InvalidOperationException("No input is expected."))), () => null), Canary(sandboxHarness), path_Canary ?? CanarySourcePath, 90, "1.0.0");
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
