using DiGi.Node.Canary.Classes;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The whole self-check on this computer: both sandboxes and a child process stop everything, each denied thing works outside, and nothing is left behind.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeCanary_Passes()
        {
            using SandboxHarness sandboxHarness = new();

            NodeCanaryResult nodeCanaryResult = await CanaryAsync(sandboxHarness);

            Assert.Empty(nodeCanaryResult.Failures);
            Assert.Empty(DiGi.Node.UI.Query.SandboxProfileNames(sandboxHarness.ProfilePrefix));
            Assert.False(Directory.Exists(Path.Combine(sandboxHarness.DirectoryPath, "data", "canary")));
            Skip.If(nodeCanaryResult.Unproven.Count > 0, string.Join("; ", nodeCanaryResult.Unproven));
            Assert.True(nodeCanaryResult.IsOk);
        }

        /// <summary>
        /// A job meant for LPAC that runs in a plain AppContainer is noticed.
        /// </summary>
        [MediumFact]
        public async Task NodeCanary_NoticesAMissingLpac()
        {
            using SandboxHarness sandboxHarness = new();

            NodeCanaryResult nodeCanaryResult = await CanaryAsync(sandboxHarness, x => sandboxHarness.Launcher.Start(Changed(x, NodeSandboxMode.AppContainer)));

            Assert.False(nodeCanaryResult.IsOk);
            Assert.Contains(nodeCanaryResult.Failures, x => x.StartsWith("Lpac: a file for all plain containers was allowed", StringComparison.Ordinal));
        }

        /// <summary>
        /// A package cache a job can write to is noticed in both sandboxes, and nothing else is.
        /// </summary>
        [MediumFact]
        public async Task NodeCanary_NoticesAWritablePackageCache()
        {
            using SandboxHarness sandboxHarness = new();
            DirectoryInfo directoryInfo = new(Path.GetDirectoryName(sandboxHarness.PackagePath)!);
            DirectorySecurity directorySecurity = directoryInfo.GetAccessControl();
            directorySecurity.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sandboxHarness.Launcher.CapabilitySid!), FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            directoryInfo.SetAccessControl(directorySecurity);

            NodeCanaryResult nodeCanaryResult = await CanaryAsync(sandboxHarness);

            Assert.Equal(2, nodeCanaryResult.Failures.Count);
            Assert.All(nodeCanaryResult.Failures, x => Assert.Contains("writing into the package cache was allowed", x, StringComparison.Ordinal));
        }

        /// <summary>
        /// A tools folder a job can write to is noticed in both sandboxes, and so is one that is not there, because nothing is proven then.
        /// </summary>
        [MediumFact]
        public async Task NodeCanary_NoticesTheToolsFolder()
        {
            using SandboxHarness sandboxHarness = new();
            NodeCanary nodeCanary = Canary(sandboxHarness);
            DirectoryInfo directoryInfo = new(Path.Combine(sandboxHarness.DirectoryPath, "data", "tools"));
            DirectorySecurity directorySecurity = directoryInfo.GetAccessControl();
            directorySecurity.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sandboxHarness.Launcher.CapabilitySid!), FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            directoryInfo.SetAccessControl(directorySecurity);

            foreach (string text in new[] { "writing into the tools folder was allowed", "writing into the tools folder was denied" })
            {
                NodeCanaryResult nodeCanaryResult = await nodeCanary.RunAsync(CanaryPath(sandboxHarness)).WaitAsync(TimeSpan.FromSeconds(25));
                Assert.Equal(2, nodeCanaryResult.Failures.Count);
                Assert.All(nodeCanaryResult.Failures, x => Assert.Contains(text, x, StringComparison.Ordinal));
                DiGi.Node.UI.Modify.TryDeleteDirectory(directoryInfo.FullName);
            }
        }

        /// <summary>
        /// Without the limits of the job object the clipboard is open, in LPAC too, and that is noticed.
        /// </summary>
        [MediumFact]
        public async Task NodeCanary_NoticesMissingUILimits()
        {
            using SandboxHarness sandboxHarness = new();

            NodeCanaryResult nodeCanaryResult = await CanaryAsync(sandboxHarness, x =>
            {
                // The package waits before it tries anything, so the limits are gone by then.
                WindowsNodeWorker? result = sandboxHarness.Launcher.Start(Changed(x, x.PackageManifest!.Sandbox, 1));
                RemoveUILimits(result!);
                return result;
            });

            Assert.False(nodeCanaryResult.IsOk);
            Assert.Contains(nodeCanaryResult.Failures, x => x.StartsWith("Lpac: the clipboard was allowed", StringComparison.Ordinal));
            Assert.Contains(nodeCanaryResult.Failures, x => x.StartsWith("AppContainer: the clipboard was allowed", StringComparison.Ordinal));
        }

        /// <summary>
        /// A worker that does not start, and a package that gives no result, are failures.
        /// </summary>
        [MediumFact]
        public async Task NodeCanary_FailsWithoutAResult()
        {
            using SandboxHarness sandboxHarness = new();
            Assert.Equal(3, (await CanaryAsync(sandboxHarness, x => null)).Failures.Count);

            // This package knows nothing of the self-check.
            NodeCanaryResult nodeCanaryResult = await CanaryAsync(sandboxHarness, path: sandboxHarness.PackagePath);
            Assert.Equal(3, nodeCanaryResult.Failures.Count);
            Assert.All(nodeCanaryResult.Failures, x => Assert.Contains("did not give its result", x, StringComparison.Ordinal));
        }

        /// <summary>
        /// The long run of the package continues after its last checkpoint.
        /// </summary>
        [MediumFact]
        public async Task NodeCanary_ContinuesFromACheckpoint()
        {
            using SandboxHarness sandboxHarness = new();
            JsonObject jsonObject_Manifest = sandboxHarness.Job("sum", NodeSandboxMode.Lpac, 1).PackageManifest!.ToJsonObject()!;
            jsonObject_Manifest["EntryPoint"] = new PackageEntryPoint("DiGi.Node.Canary.dll", typeof(CanaryProbe).Namespace + ".NodeCanaryTask").ToJsonObject();
            jsonObject_Manifest["Files"] = new JsonArray(new PackageFile("lib/DiGi.Node.Canary.dll", new string('0', 64), 1).ToJsonObject());
            NodeWorkerStart nodeWorkerStart = new()
            {
                JobId = Guid.NewGuid(),
                JobDirectory = Directory.CreateDirectory(Path.Combine(sandboxHarness.DirectoryPath, "long")).FullName,
                PackageManifest = new PackageManifest(jsonObject_Manifest),
                Paths = new Dictionary<string, string>() { ["lib/DiGi.Node.Canary.dll"] = CanaryPath(sandboxHarness) },
                InputJson = "{\"values\":[1,2],\"steps\":4,\"stepMilliseconds\":50}",
                CheckpointJson = "{\"step\":2}",
                MemoryMiB = 256,
                Threads = 1,
            };

            using WindowsNodeWorker windowsNodeWorker = sandboxHarness.Launcher.Start(nodeWorkerStart)!;
            List<NodeWorkerReport> nodeWorkerReports = Reports(windowsNodeWorker);
            NodeWorkerOutcome nodeWorkerOutcome = await EndAsync(windowsNodeWorker);

            JsonNode jsonNode = JsonNode.Parse(nodeWorkerOutcome.ResultJson!)!;
            Assert.Equal((3, 2), ((int)jsonNode["sum"]!, (int)jsonNode["first"]!));
            Assert.Equal(["{\"step\":3}", "{\"step\":4}"], nodeWorkerReports.FindAll(x => x.CheckpointJson is not null).ConvertAll(x => x.CheckpointJson!));
        }

        /// <summary>
        /// How one probe is judged: a denial counts only when it works outside, a probe that did not run fails, and what depends on the network of the moment is left open.
        /// </summary>
        [Fact]
        public void NodeCanaryResult_Judges()
        {
            (string Kind, bool IsAllowed, string? Inside, int Code, string Outside, bool IsNetworkBlockProven, bool? Expected)[] cases =
            [
                (CanaryProbe.Read, false, CanaryProbe.Denied, 5, CanaryProbe.Allowed, true, true),
                (CanaryProbe.Read, false, CanaryProbe.Allowed, 0, CanaryProbe.Allowed, true, false),
                (CanaryProbe.Read, false, CanaryProbe.Denied, 5, CanaryProbe.Denied, true, false),
                (CanaryProbe.Read, false, CanaryProbe.Broken, 5, CanaryProbe.Allowed, true, false),
                (CanaryProbe.Read, false, null, 0, CanaryProbe.Allowed, true, false),
                (CanaryProbe.Read, true, CanaryProbe.Allowed, 0, CanaryProbe.Denied, true, true),
                (CanaryProbe.Read, true, CanaryProbe.Denied, 5, CanaryProbe.Allowed, true, false),
                (CanaryProbe.Connect, false, CanaryProbe.Denied, 10013, CanaryProbe.Allowed, true, true),
                (CanaryProbe.Connect, false, CanaryProbe.Denied, 10060, CanaryProbe.Allowed, true, null),
                (CanaryProbe.Connect, false, CanaryProbe.Denied, 10107, CanaryProbe.Allowed, false, true),
                (CanaryProbe.Connect, false, CanaryProbe.Denied, 10013, CanaryProbe.Denied, true, null),
                (CanaryProbe.Connect, false, CanaryProbe.Allowed, 0, CanaryProbe.Allowed, true, false),
                (CanaryProbe.Resolve, false, CanaryProbe.Denied, 11001, CanaryProbe.Denied, true, null),
                (CanaryProbe.Clipboard, false, CanaryProbe.Denied, 5, CanaryProbe.Denied, true, false),
                (CanaryProbe.Clipboard, false, CanaryProbe.Denied, 5, CanaryProbe.Busy, true, null),
                (CanaryProbe.Clipboard, false, CanaryProbe.Busy, 5, CanaryProbe.Allowed, true, null),
            ];

            foreach ((string kind, bool isAllowed, string? inside, int code, string outside, bool isNetworkBlockProven, bool? expected) in cases)
            {
                Dictionary<string, (string Outcome, int Code)> results = [];
                if (inside is not null)
                {
                    results["x"] = (inside, code);
                }

                NodeCanaryResult nodeCanaryResult = DiGi.Node.UI.Query.NodeCanaryResult("Lpac", [new NodeCanaryProbe("x", isAllowed, kind)], new Dictionary<string, (string Outcome, int Code)>() { ["x"] = (outside, 0) }, results, isNetworkBlockProven);
                Assert.True(nodeCanaryResult.IsOk == expected, string.Join(" ", kind, isAllowed, inside, code, outside));
            }

            Assert.False(DiGi.Node.UI.Query.NodeCanaryResult("Lpac", [new NodeCanaryProbe("x", false, CanaryProbe.Read)], new Dictionary<string, (string Outcome, int Code)>(), null, true).IsOk);
        }

        private static string CanaryPath(SandboxHarness sandboxHarness)
        {
            string result = Path.Combine(Path.GetDirectoryName(sandboxHarness.PackagePath)!, "DiGi.Node.Canary.dll");
            if (!File.Exists(result))
            {
                File.Copy(CanarySourcePath, result);
            }

            return result;
        }

        private static string CanarySourcePath => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Node.UI", "bin", "DiGi.Node.Canary.dll"));

        private static NodeCanary Canary(SandboxHarness sandboxHarness, Func<NodeWorkerStart, WindowsNodeWorker?>? func = null)
        {
            string directory = Directory.CreateDirectory(Path.Combine(sandboxHarness.DirectoryPath, "data")).FullName;

            // The package cache makes it before the self-check runs.
            string directory_Tools = Path.Combine(directory, "tools");
            Assert.True(Directory.Exists(directory_Tools) || DiGi.Node.UI.Create.SandboxDirectory(directory_Tools, sandboxHarness.Launcher.CapabilitySid!, false) is not null);
            return new NodeCanary((x, cancellationToken) => func is null ? sandboxHarness.Launcher.Start(x, cancellationToken) : func(x), directory, Path.Combine(sandboxHarness.DirectoryPath, "app"), new Uri("https://api.digiproject.uk"), sandboxHarness.ProfilePrefix);
        }

        private static async Task<NodeCanaryResult> CanaryAsync(SandboxHarness sandboxHarness, Func<NodeWorkerStart, WindowsNodeWorker?>? func = null, string? path = null)
        {
            return await Canary(sandboxHarness, func).RunAsync(path ?? CanaryPath(sandboxHarness)).WaitAsync(TimeSpan.FromSeconds(25));
        }

        // The same start in another sandbox, or with a pause of a second at its beginning.
        private static NodeWorkerStart Changed(NodeWorkerStart nodeWorkerStart, NodeSandboxMode nodeSandboxMode, int steps = 0)
        {
            JsonObject jsonObject_Manifest = nodeWorkerStart.PackageManifest!.ToJsonObject()!;
            jsonObject_Manifest["Sandbox"] = nodeSandboxMode.ToString();
            JsonNode jsonNode_Input = JsonNode.Parse(nodeWorkerStart.InputJson!)!;
            jsonNode_Input["steps"] = steps;
            return new NodeWorkerStart()
            {
                JobId = nodeWorkerStart.JobId,
                JobDirectory = nodeWorkerStart.JobDirectory,
                PackageManifest = new PackageManifest(jsonObject_Manifest),
                Paths = nodeWorkerStart.Paths,
                InputJson = jsonNode_Input.ToJsonString(),
                MemoryMiB = nodeWorkerStart.MemoryMiB,
                Threads = nodeWorkerStart.Threads,
                WallClock = nodeWorkerStart.WallClock,
            };
        }

        private static unsafe void RemoveUILimits(WindowsNodeWorker windowsNodeWorker)
        {
            const BindingFlags bindingFlags = BindingFlags.Instance | BindingFlags.NonPublic;
            NodeSandbox nodeSandbox = (NodeSandbox)typeof(WindowsNodeWorker).GetField("nodeSandbox", bindingFlags)!.GetValue(windowsNodeWorker)!;
            SafeNativeHandle safeNativeHandle = (SafeNativeHandle)typeof(NodeJobObject).GetField("safeNativeHandle", bindingFlags)!.GetValue(nodeSandbox.NodeJobObject)!;
            uint restrictions = 0;
            Assert.NotEqual(0, NativeMethods.SetInformationJobObject(safeNativeHandle, NativeMethods.JobBasicUIRestrictions, &restrictions, sizeof(uint)));
        }
    }
}
