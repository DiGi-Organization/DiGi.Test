using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that every input lies unpacked in a folder of the job named by numbers, whatever its file name says, and that a second start of the job makes the folder anew.
        /// </summary>
        [Fact]
        public async Task NodeStepInputs_Unpacks()
        {
            using ArtifactHarness artifactHarness = new();
            byte[] bytes_Objects = ArtifactObjects(count: 3);
            string sha256_Objects = artifactHarness.Offer(bytes_Objects, NodeArtifactKind.Object);
            string[] fileNames = ["weather.EPW", "..\\..\\evil.exe:x", "CON", "a.b c", "a.toolongext", string.Empty, "C:\\Windows\\win.ini"];
            string[] extensions = [".epw", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, ".ini"];
            string[] sha256s = [.. fileNames.Select((x, i) => artifactHarness.Offer([(byte)i], NodeArtifactKind.File))];
            NodeStepRequestInput[] nodeStepRequestInputs = [FileInput(sha256s, fileNames), new("con", NodeArtifactKind.Object, 3, 3, [sha256_Objects, sha256_Objects], null, null)];
            string directory = Path.Combine(artifactHarness.DirectoryPath, "jobs", "a");
            string path_Old = Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "inputs", "7")).FullName, "old");
            File.WriteAllText(path_Old, "old");

            (IReadOnlyDictionary<string, IReadOnlyList<string>>? paths, NodeWorkerOutcome? nodeWorkerOutcome) = await new NodeStepInputs(artifactHarness.Cache()).PrepareAsync(StepClaim(true, nodeStepRequestInputs), StepManifest(), directory, new NodeJobToken("token"));

            Assert.Null(nodeWorkerOutcome?.Message);
            Assert.Equal(["con", "weather"], paths!.Keys.Order());
            Assert.Equal(extensions.Select((x, i) => Path.Combine(directory, "inputs", "1", i + x)), paths["weather"]);
            Assert.Equal([Path.Combine(directory, "inputs", "0", "0"), Path.Combine(directory, "inputs", "0", "1")], paths["con"]);
            Assert.All(paths["weather"].Select((x, i) => (x, i)), x => Assert.Equal([(byte)x.i], File.ReadAllBytes(x.x)));
            Assert.All(paths["con"], x => Assert.Equal(bytes_Objects, File.ReadAllBytes(x)));
            Assert.Equal([Path.Combine(directory, "inputs")], Directory.GetFileSystemEntries(directory));
            Assert.Equal(9, Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(8, artifactHarness.Offsets.Count);
        }

        /// <summary>
        /// Verifies that the inputs of somebody else's job, or of one without a named owner, leave nothing in the cache and take nothing from it.
        /// </summary>
        [Fact]
        public async Task NodeStepInputs_Private()
        {
            using ArtifactHarness artifactHarness = new();
            string sha256 = artifactHarness.Offer([1, 2, 3], NodeArtifactKind.File);
            NodeStepInputs nodeStepInputs = new(artifactHarness.Cache());

            foreach (bool? isNodeOwner in new bool?[] { false, null })
            {
                string directory = Path.Combine(artifactHarness.DirectoryPath, "jobs", $"{isNodeOwner}a");
                (IReadOnlyDictionary<string, IReadOnlyList<string>>? paths, _) = await nodeStepInputs.PrepareAsync(StepClaim(isNodeOwner, FileInput([sha256], ["a.epw"])), StepManifest(), directory, new NodeJobToken("token"));

                Assert.Equal([1, 2, 3], File.ReadAllBytes(paths!["weather"].Single()));
                Assert.Equal([Path.Combine(directory, "inputs")], Directory.GetFileSystemEntries(directory));
                Assert.False(Directory.Exists(artifactHarness.ArtifactsPath));
            }

            Assert.Equal(2, artifactHarness.Offsets.Count);
            Assert.Null((await nodeStepInputs.PrepareAsync(StepClaim(true, FileInput([sha256], null)), StepManifest(), Path.Combine(artifactHarness.DirectoryPath, "jobs", "b"), new NodeJobToken("token"))).NodeWorkerOutcome);
            Assert.True(File.Exists(artifactHarness.StoredPath(sha256)));
            Assert.Null((await nodeStepInputs.PrepareAsync(StepClaim(false, FileInput([sha256], null)), StepManifest(), Path.Combine(artifactHarness.DirectoryPath, "jobs", "c"), new NodeJobToken("token"))).NodeWorkerOutcome);
            Assert.Equal(4, artifactHarness.Offsets.Count);
        }

        /// <summary>
        /// Verifies that a type the package does not allow, an input it does not have and a request that cannot be read end the job, and that not even the inputs that passed stay behind.
        /// </summary>
        [Fact]
        public async Task NodeStepInputs_Refuses()
        {
            using ArtifactHarness artifactHarness = new();
            string sha256_Good = artifactHarness.Offer([1], NodeArtifactKind.File);
            NodeStepInputs nodeStepInputs = new(artifactHarness.Cache());
            string directory = Path.Combine(artifactHarness.DirectoryPath, "jobs", "a");

            // An element of another type, one that is allowed inside only, another type inside, and content that is no list of objects.
            foreach (byte[] bytes in new byte[][] { ArtifactObjects("Facts.Other"), ArtifactObjects(ArtifactTypeName_Inner), ArtifactObjects(typeName_Inner: "Facts.Other"), "{}"u8.ToArray(), "[1]"u8.ToArray(), "[{}]"u8.ToArray(), "["u8.ToArray() })
            {
                string sha256 = artifactHarness.Offer(bytes, NodeArtifactKind.Object);
                await refusesAsync(StepClaim(true, FileInput([sha256_Good], null), new("con", NodeArtifactKind.Object, 1, 1, [sha256], null, null)));
                Assert.True(File.Exists(artifactHarness.StoredPath(sha256)));
            }

            int requests = artifactHarness.Requests;
            await refusesAsync(StepClaim(true, FileInput([sha256_Good], null), FileInput([sha256_Good], null)));
            await refusesAsync(StepClaim(true, new NodeStepRequestInput("other", NodeArtifactKind.File, 1, 1, [sha256_Good], null, null)));
            await refusesAsync(StepClaim(true, new NodeStepRequestInput("con", NodeArtifactKind.File, 1, 1, [sha256_Good], null, null)));
            await refusesAsync(StepClaim(true, FileInput(["../a"], null)));
            foreach (string? inputJson in new string?[] { null, "{", "[]" })
            {
                await refusesAsync(StepClaim(true, inputJson));
            }

            Assert.Equal(requests, artifactHarness.Requests);

            async Task refusesAsync(NodeJobClaimResult nodeJobClaimResult)
            {
                (IReadOnlyDictionary<string, IReadOnlyList<string>>? paths, NodeWorkerOutcome? nodeWorkerOutcome) = await nodeStepInputs.PrepareAsync(nodeJobClaimResult, StepManifest(), directory, new NodeJobToken("token"));
                Assert.Null(paths);
                Assert.Equal((NodeJobReason.PackageRejected, "InputRejected"), (nodeWorkerOutcome!.Reason, nodeWorkerOutcome.ErrorType));
                Assert.False(Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any());
            }
        }

        /// <summary>
        /// Verifies that a file damaged on the disk is found before the step starts and fetched once more, and that the job ends when no more room is left while it is unpacked.
        /// </summary>
        [Fact]
        public async Task NodeStepInputs_Damaged()
        {
            using ArtifactHarness artifactHarness = new();
            byte[] bytes = ArtifactObjects(count: 500);
            string sha256 = artifactHarness.Offer(bytes, NodeArtifactKind.Object);
            NodeJobClaimResult nodeJobClaimResult = StepClaim(true, new NodeStepRequestInput("con", NodeArtifactKind.Object, 1, 1, [sha256], null, null));
            string directory = Path.Combine(artifactHarness.DirectoryPath, "jobs", "a");
            NodeStepInputs nodeStepInputs = new(artifactHarness.Cache());
            Assert.Null((await nodeStepInputs.PrepareAsync(nodeJobClaimResult, StepManifest(), directory, new NodeJobToken("token"))).NodeWorkerOutcome);

            // Another content that every rule allows, one that cannot be unpacked, and one that is cut off.
            int downloads = 1;
            foreach (byte[] bytes_Damaged in new byte[][] { ArtifactFile(ArtifactObjects(count: 499)), RandomBytes(100), artifactHarness.Files[sha256][..^20] })
            {
                File.WriteAllBytes(artifactHarness.StoredPath(sha256), bytes_Damaged);
                (IReadOnlyDictionary<string, IReadOnlyList<string>>? paths, _) = await nodeStepInputs.PrepareAsync(nodeJobClaimResult, StepManifest(), directory, new NodeJobToken("token"));
                Assert.Equal(bytes, File.ReadAllBytes(paths!["con"].Single()));
                Assert.Equal(++downloads, artifactHarness.Offsets.Count);
            }

            // Another job reads the damaged file at the same time, and both get the good one.
            File.WriteAllBytes(artifactHarness.StoredPath(sha256), RandomBytes(100));
            (FileStream? fileStream_Other, _) = await artifactHarness.Cache().OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.Object, null, new NodeJobToken("token"));
            using (fileStream_Other)
            {
                Assert.Null((await nodeStepInputs.PrepareAsync(nodeJobClaimResult, StepManifest(), directory, new NodeJobToken("token"))).NodeWorkerOutcome);
                Assert.Equal(++downloads, artifactHarness.Offsets.Count);
            }

            artifactHarness.Settings.MinFreeDiskGiB = 1_000_000;
            using FileStream fileStream = new(artifactHarness.StoredPath(sha256), FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.Equal("DiskSpace", (await nodeStepInputs.PrepareAsync(nodeJobClaimResult, StepManifest(), directory, new NodeJobToken("token"))).NodeWorkerOutcome?.ErrorType);
            Assert.False(Directory.EnumerateFileSystemEntries(directory).Any());
        }

        private static NodeStepRequestInput FileInput(IEnumerable<string> sha256s, IEnumerable<string>? fileNames)
        {
            return new NodeStepRequestInput("weather", NodeArtifactKind.File, 1, 1, sha256s, fileNames, null);
        }

        private static NodeJobClaimResult StepClaim(bool? isNodeOwner, params NodeStepRequestInput[] nodeStepRequestInputs)
        {
            return StepClaim(isNodeOwner, new NodeStepRequest("{}", nodeStepRequestInputs).ToJsonObject()!.ToJsonString());
        }

        private static NodeJobClaimResult StepClaim(bool? isNodeOwner, string? inputJson)
        {
            return new NodeJobClaimResult(Guid.NewGuid(), Guid.NewGuid(), 120, 0, 0, isNodeOwner is bool isNodeOwner_Value ? new NodeJobOwner(isNodeOwner_Value, null, null, null) : null, null, 0, 1, null, inputJson, null, null, null, null, null, null);
        }

        // The first input has a name Windows keeps for a device; a manifest allows it.
        private static PackageManifest StepManifest()
        {
            PackagePort[] packagePorts = [new("con", NodeArtifactKind.Object, PackagePortCount.Many, [ArtifactTypeName], null), new("weather", NodeArtifactKind.File, PackagePortCount.Many, null, ["application/octet-stream"])];
            return new PackageManifest("digi.step", "1.0.0", PackageTrust.System, PackageKind.Step, 1, "net10.0", null, null, null, NodeSandboxMode.Lpac, "{}", null, null, null, null, null, packagePorts_Input: packagePorts, typeNames: [ArtifactTypeName, ArtifactTypeName_Inner]);
        }
    }
}
