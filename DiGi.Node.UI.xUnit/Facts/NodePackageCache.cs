using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a download that breaks at any place goes on where it stopped, that no byte is fetched twice, and that the package is then used without the server.
        /// </summary>
        [Fact]
        public async Task NodePackageCache_Continues()
        {
            using PackageHarness packageHarness = new();
            byte[] bytes = RandomBytes(300_000);
            NodePackageReference nodePackageReference = packageHarness.Offer(("lib/a.dll", bytes));
            int length = packageHarness.Server.Packages[nodePackageReference.Sha256!].Length;
            int[] cuts = [0, 1, 65_535, 100_001, length - 1 - 165_537];
            Array.ForEach(cuts, packageHarness.Server.Cuts.Enqueue);

            NodePackageCache nodePackageCache = packageHarness.Cache();
            NodePackageResult nodePackageResult = await nodePackageCache.GetAsync(nodePackageReference, PackageCapabilitySid);

            Assert.Null(nodePackageResult.NodeWorkerOutcome?.Message);
            Assert.Equal([0, 0, 1, 65_536, 165_537, length - 1], packageHarness.Server.Offsets);
            Assert.Equal(cuts.Length, packageHarness.Delays.Count);
            string path = nodePackageResult.Paths!["lib/a.dll"];
            Assert.Equal(Path.Combine(packageHarness.FilesPath, PackageHash(bytes) + ".dll"), path);
            Assert.Equal(bytes, File.ReadAllBytes(path));

            Assert.Equal(path, (await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid)).Paths!["lib/a.dll"]);
            Assert.Equal(1, packageHarness.Server.ManifestRequests);
            Assert.Equal(6, packageHarness.Server.Offsets.Count);
            Assert.Equal(2, Directory.GetFiles(packageHarness.PackagesPath).Length);
        }

        /// <summary>
        /// Verifies that a download goes on after the tray was closed and has cleaned its folder at the start.
        /// </summary>
        [Fact]
        public async Task NodePackageCache_Restart()
        {
            using PackageHarness packageHarness = new();
            NodePackageReference nodePackageReference = packageHarness.Offer(("lib/a.dll", RandomBytes(200_000)));
            packageHarness.Server.Cuts.Enqueue(150_000);
            packageHarness.Server.IsSilent = true;

            using CancellationTokenSource cancellationTokenSource = new();
            Task<NodePackageResult> task = packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid, cancellationTokenSource.Token);
            string path = Path.Combine(packageHarness.PackagesPath, nodePackageReference.Sha256 + ".partial");
            await UntilAsync(() => File.Exists(path) && new FileInfo(path).Length > 100_000, 10);
            await cancellationTokenSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);

            new NodeJobStore(packageHarness.DirectoryPath).Clean();
            Assert.Equal(150_000, new FileInfo(path).Length);

            Assert.Null((await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid)).NodeWorkerOutcome);
            Assert.Equal([0, 150_000], packageHarness.Server.Offsets);
        }

        /// <summary>
        /// Verifies that the right package arrives whatever the server does with the part it is asked for, and whatever is left of an earlier download.
        /// </summary>
        [Fact]
        public async Task NodePackageCache_Parts()
        {
            await runAsync(x => x.Server.IgnoresRange = true, [0, 1000, 0], 1000);
            await runAsync(x => x.Server.IgnoresRange = true, [0, 1000]);

            // Another package behind the same address, and a part nobody asked for.
            await runAsync(x => once(x, y => x.Server.Part(RandomBytes(5000, 2), "other", 1000)), [0, 1000, 0]);
            await runAsync(x => once(x, y => x.Server.Part(x.Server.Packages.Values.Single(), x.Server.Packages.Keys.Single(), 2000)), [0, 1000, 0]);
            await runAsync(x => once(x, y => FakePackageServer.OutOfRange(500)), [0, 1000, 0]);

            // What is on the disk is already everything, something else, or too much.
            await runAsync(x => write(x, y => y), [51_000], 0, false);
            await runAsync(x => write(x, y => [.. y.Take(1000).Select(_ => (byte)7)]), [1000, 0], 0, false);
            await runAsync(x => write(x, y => [.. y, 1, 2, 3]), [51_003, 0], 0, false);

            static void once(PackageHarness packageHarness, Func<HttpRequestMessage, HttpResponseMessage> func)
            {
                packageHarness.Server.Override = x =>
                {
                    if (x.Headers.Range is null)
                    {
                        return null;
                    }

                    packageHarness.Server.Override = null;
                    return func(x);
                };
            }

            static void write(PackageHarness packageHarness, Func<byte[], byte[]> func)
            {
                Directory.CreateDirectory(packageHarness.PackagesPath);
                (string sha256, byte[] bytes) = packageHarness.Server.Packages.Single();
                File.WriteAllBytes(Path.Combine(packageHarness.PackagesPath, sha256 + ".partial"), func(bytes));
            }

            static async Task runAsync(Action<PackageHarness> action, long[] offsets, int cut_Second = 0, bool isCut = true)
            {
                using PackageHarness packageHarness = new();
                byte[] bytes = RandomBytes(50_000);
                NodePackageReference nodePackageReference = packageHarness.Offer(("lib/a.dll", bytes));
                int length = packageHarness.Server.Packages.Values.Single().Length;
                if (isCut)
                {
                    packageHarness.Server.Cuts.Enqueue(1000);
                }

                if (cut_Second > 0)
                {
                    packageHarness.Server.Cuts.Enqueue(0);
                }

                action(packageHarness);
                NodePackageResult nodePackageResult = await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid);

                Assert.Null(nodePackageResult.NodeWorkerOutcome?.Message);
                Assert.Equal(bytes, File.ReadAllBytes(nodePackageResult.Paths!["lib/a.dll"]));
                Assert.Equal(offsets.Select(x => x > 50_000 ? x - 51_000 + length : x), packageHarness.Server.Offsets);
            }
        }

        /// <summary>
        /// Verifies that a package somebody changed, or nobody trusted has signed, is refused and that none of its files gets where a job could load it.
        /// </summary>
        [Fact]
        public async Task NodePackageCache_Rejects()
        {
            (string, byte[]) file = ("lib/a.dll", RandomBytes(2000));
            (string, byte[]) file_Changed = ("lib/a.dll", RandomBytes(2000, 2));
            byte[] manifest = PackageHarness.Manifest([file]).ToSystem_Bytes()!;

            // The server does not say which key signed: a right signature is found, a wrong one stays wrong.
            using (PackageHarness packageHarness = new())
            {
                NodePackageReference nodePackageReference = packageHarness.Offer(file);
                NodeSignedManifestResult nodeSignedManifestResult = packageHarness.Server.Manifests[nodePackageReference.Sha256!];
                packageHarness.Server.Manifests[nodePackageReference.Sha256!] = new NodeSignedManifestResult(nodeSignedManifestResult.Manifest, new PackageSignature(NodeSignatureAlgorithm.EcdsaP256Sha256, null, nodeSignedManifestResult.Signature!.Value));
                Assert.Null((await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid)).NodeWorkerOutcome?.Message);
            }

            // Refused before anything large is downloaded.
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            await runAsync(x => x.Offer(manifest, PackageZip(manifest, file), eCDsa), "signature", 0);
            await runAsync(x =>
            {
                NodePackageReference y = x.Offer(manifest, PackageZip(manifest, file), eCDsa);
                x.Server.Manifests[y.Sha256!] = new NodeSignedManifestResult(x.Server.Manifests[y.Sha256!].Manifest, new PackageSignature(NodeSignatureAlgorithm.EcdsaP256Sha256, null, x.Server.Manifests[y.Sha256!].Signature!.Value));
                return y;
            }, "signature", 0);
            await runAsync(x => x.Offer(PackageHarness.Manifest([("../a.dll", [1])]), file), "", 0);
            await runAsync(x => { NodePackageReference y = x.Offer(file); return new NodePackageReference(y.Sha256, new string('0', 64), y.Trust, null); }, "manifest is not the one", 0);
            await runAsync(x =>
            {
                NodePackageReference y = x.Offer(file);
                x.Server.Manifests[y.Sha256!] = new NodeSignedManifestResult(System.Convert.ToBase64String(PackageHarness.Manifest([file_Changed]).ToSystem_Bytes()!), x.Server.Manifests[y.Sha256!].Signature);
                return new NodePackageReference(y.Sha256, null, y.Trust, null);
            }, "signature", 0);
            await runAsync(x => new NodePackageReference("../../a", null, PackageTrust.System, null), "names no package", 0);
            await runAsync(x => new NodePackageReference(new string('A', 64), null, PackageTrust.System, null), "names no package", 0);

            // Refused after the download.
            await runAsync(x => x.Offer(PackageHarness.Manifest([file]), file_Changed), "differs", 1);
            await runAsync(x => x.Offer(PackageHarness.Manifest([file]), file, ("lib/b.dll", [1])), "does not list", 1);
            await runAsync(x => x.Offer(PackageHarness.Manifest([file], PackageTrust.User), file), "trust level", 1);
            await runAsync(x => x.Offer(PackageHarness.Manifest([file], runtimeApi: 2), file), "runtime API", 1);
            await runAsync(x => { NodePackageReference y = x.Offer(file); x.Server.Packages[y.Sha256!] = PackageZip(manifest, file_Changed); return y; }, "not the one the job names", 3);

            static async Task runAsync(Func<PackageHarness, NodePackageReference> func, string message, int downloads)
            {
                using PackageHarness packageHarness = new();
                NodePackageReference nodePackageReference = func(packageHarness);
                NodePackageResult nodePackageResult = await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid);

                Assert.Equal(NodeJobReason.PackageRejected, nodePackageResult.NodeWorkerOutcome?.Reason);
                Assert.Contains(message, nodePackageResult.NodeWorkerOutcome!.Message, StringComparison.Ordinal);
                Assert.Null(nodePackageResult.Paths);
                Assert.Equal(downloads, packageHarness.Server.Offsets.Count);
                Assert.False(Directory.Exists(packageHarness.FilesPath) && Directory.EnumerateFileSystemEntries(packageHarness.FilesPath).Any());
                Assert.False(Directory.Exists(packageHarness.PackagesPath) && Directory.GetFiles(packageHarness.PackagesPath, "*.zip").Length != 0);
            }
        }

        /// <summary>
        /// Verifies that damage on the disk is found before the next start and repaired: a loaded file from the stored package, a stored package from the server.
        /// </summary>
        [Fact]
        public async Task NodePackageCache_Damaged()
        {
            using PackageHarness packageHarness = new();
            byte[] bytes = RandomBytes(2000);
            NodePackageReference nodePackageReference = packageHarness.Offer(("lib/a.dll", bytes));
            NodePackageCache nodePackageCache = packageHarness.Cache();
            string path = (await nodePackageCache.GetAsync(nodePackageReference, PackageCapabilitySid)).Paths!["lib/a.dll"];

            await damageAsync(path, 1);
            await damageAsync(Path.Combine(packageHarness.PackagesPath, nodePackageReference.Sha256 + ".zip"), 2);
            await damageAsync(Path.Combine(packageHarness.PackagesPath, nodePackageReference.Sha256 + ".json"), 3);

            async Task damageAsync(string path_Damaged, int downloads)
            {
                byte[] bytes_Damaged = File.ReadAllBytes(path_Damaged);
                bytes_Damaged[bytes_Damaged.Length / 2] ^= 0xFF;
                bytes_Damaged[0] ^= 0xFF;
                File.WriteAllBytes(path_Damaged, bytes_Damaged);

                Assert.Null((await nodePackageCache.GetAsync(nodePackageReference, PackageCapabilitySid)).NodeWorkerOutcome?.Message);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                Assert.Equal(downloads, packageHarness.Server.Offsets.Count);
            }
        }

        /// <summary>
        /// Verifies that jobs that start together share one download, and that packages with the same file share it on the disk.
        /// </summary>
        [Fact]
        public async Task NodePackageCache_Shared()
        {
            using PackageHarness packageHarness = new();
            (string, byte[]) file = ("lib/shared.dll", RandomBytes(100_000));
            NodePackageReference nodePackageReference_1 = packageHarness.Offer(("lib/a.dll", RandomBytes(100, 2)), file);
            NodePackageReference nodePackageReference_2 = packageHarness.Offer(("lib/a.dll", RandomBytes(100, 3)), file);
            NodePackageCache nodePackageCache = packageHarness.Cache();

            NodePackageReference[] nodePackageReferences = [nodePackageReference_1, nodePackageReference_1, nodePackageReference_2, nodePackageReference_2, nodePackageReference_1];
            NodePackageResult[] nodePackageResults = await Task.WhenAll(nodePackageReferences.Select(x => Task.Run(() => nodePackageCache.GetAsync(x, PackageCapabilitySid))));

            Assert.All(nodePackageResults, x => Assert.Null(x.NodeWorkerOutcome?.Message));
            Assert.Equal(2, packageHarness.Server.Offsets.Count);
            Assert.Single(nodePackageResults.Select(x => x.Paths!["lib/shared.dll"]).Distinct());
            Assert.Equal(2, nodePackageResults.Select(x => x.Paths!["lib/a.dll"]).Distinct().Count());
            Assert.Equal(3, Directory.GetFiles(packageHarness.FilesPath).Length);
        }

        /// <summary>
        /// Verifies which answers end the job, that a pause the server asks for is kept, and that a connection without a byte is given up and continued.
        /// </summary>
        [Fact]
        public async Task NodePackageCache_Refusals()
        {
            using (PackageHarness packageHarness = new())
            {
                NodePackageReference nodePackageReference = packageHarness.Offer(("lib/a.dll", [1]));
                packageHarness.Server.Override = _ => JsonAnswer(404, new NodeErrorResult("NotFound", "No."));
                NodeWorkerOutcome? nodeWorkerOutcome = (await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid)).NodeWorkerOutcome;
                Assert.Equal((NodeJobReason.Crash, "PackageDownload"), (nodeWorkerOutcome!.Reason, nodeWorkerOutcome.ErrorType));
                Assert.Single(packageHarness.Server.Offsets);

                packageHarness.Server.Override = _ => JsonAnswer(503, new NodeErrorResult(null, "No."), TimeSpan.FromSeconds(90));
                Assert.Equal("PackageDownload", (await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid)).NodeWorkerOutcome?.ErrorType);
                Assert.Equal(11, packageHarness.Server.Offsets.Count);
                Assert.All(packageHarness.Delays, x => Assert.Equal(TimeSpan.FromSeconds(90), x));

                // Without an answer the job waits: 30 tries are not the end of it.
                int failures = 30;
                packageHarness.Server.Override = _ => failures-- > 0 ? throw new HttpRequestException("No connection.") : null;
                Assert.Null((await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid)).NodeWorkerOutcome);
                Assert.All(packageHarness.Delays, x => Assert.InRange(x, TimeSpan.Zero, TimeSpan.FromSeconds(90)));
            }

            using (PackageHarness packageHarness = new())
            {
                NodePackageReference nodePackageReference = packageHarness.Offer(("lib/a.dll", RandomBytes(5000)));
                packageHarness.Server.Cuts.Enqueue(1000);
                packageHarness.Server.IsSilent = true;
                Assert.Null((await packageHarness.Cache(TimeSpan.FromMilliseconds(300)).GetAsync(nodePackageReference, PackageCapabilitySid)).NodeWorkerOutcome);
                Assert.Equal([0, 1000], packageHarness.Server.Offsets);
            }
        }

        /// <summary>
        /// Verifies that a folder that leads somewhere else is not used, that one sandboxes could write to is corrected first, and that a full disk ends the job before the download.
        /// </summary>
        [Fact]
        public async Task NodePackageCache_Folders()
        {
            using PackageHarness packageHarness = new();
            NodePackageReference nodePackageReference = packageHarness.Offer(("lib/a.dll", [1]));

            string directory_Outside = Directory.CreateDirectory(Path.Combine(packageHarness.DirectoryPath, "outside")).FullName;
            string path_Tools = Path.Combine(packageHarness.DirectoryPath, "tools");
            foreach (string path in new string[] { packageHarness.PackagesPath, packageHarness.FilesPath, path_Tools })
            {
                using (Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{directory_Outside}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
                {
                    await process.WaitForExitAsync();
                    Assert.Equal(0, process.ExitCode);
                }

                Assert.Equal("PackageCache", await errorAsync());
                Assert.Empty(Directory.EnumerateFileSystemEntries(directory_Outside));
                Directory.Delete(path);
                DiGi.Node.UI.Modify.TryDeleteDirectory(packageHarness.FilesPath);
            }

            // Sandboxes could write there: the right is taken away before anything is put into the folder.
            Assert.NotNull(DiGi.Node.UI.Create.SandboxDirectory(packageHarness.FilesPath, PackageCapabilitySid, true));
            Assert.Null(await errorAsync());
            foreach (string path in new string[] { packageHarness.FilesPath, path_Tools })
            {
                FileSystemAccessRule fileSystemAccessRule = new DirectoryInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Single(x => x.IdentityReference.Value == PackageCapabilitySid);
                Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, fileSystemAccessRule.FileSystemRights);
            }

            packageHarness.Server.Offsets.Clear();
            DiGi.Node.UI.Modify.TryDeleteDirectory(packageHarness.FilesPath);
            DiGi.Node.UI.Modify.TryDeleteDirectory(packageHarness.PackagesPath);

            packageHarness.Settings.MinFreeDiskGiB = 1_000_000;
            Assert.Equal("DiskSpace", await errorAsync());
            Assert.Empty(packageHarness.Server.Offsets);

            packageHarness.Settings.MinFreeDiskGiB = 0;
            Assert.Null(await errorAsync());

            async Task<string?> errorAsync()
            {
                return (await packageHarness.Cache().GetAsync(nodePackageReference, PackageCapabilitySid)).NodeWorkerOutcome?.ErrorType;
            }
        }

        /// <summary>
        /// Verifies what the sweep deletes: what nobody used for 30 days, unfinished downloads after 7, and above the share of the cache the oldest files that no running job can hold.
        /// </summary>
        [Fact]
        public void NodePackageCache_Sweep()
        {
            using PackageHarness packageHarness = new();
            Directory.CreateDirectory(packageHarness.FilesPath);
            Directory.CreateDirectory(packageHarness.PackagesPath);
            string[] paths =
            [
                write(packageHarness.FilesPath, "old.dll", 31),
                write(packageHarness.PackagesPath, "old.zip", 31),
                write(packageHarness.PackagesPath, "old.partial", 8),
                write(packageHarness.PackagesPath, "new.partial", 6),
                write(packageHarness.FilesPath, "first.dll", 20),
                write(packageHarness.FilesPath, "second.dll", 10),
                write(packageHarness.FilesPath, "used.dll", 0.9),
            ];
            NodePackageCache nodePackageCache = packageHarness.Cache();

            packageHarness.Settings.PackageCacheGiB = 1;
            nodePackageCache.Sweep();
            Assert.Equal(paths[3..], paths.Where(File.Exists));

            nodePackageCache.Sweep((1024L * 1024 * 1024) - 3500);
            Assert.Equal([paths[3], paths[5], paths[6]], paths.Where(File.Exists));

            nodePackageCache.Sweep(1024L * 1024 * 1024);
            Assert.Equal([paths[6]], paths.Where(File.Exists));

            string write(string directory, string name, double days)
            {
                string path = Path.Combine(directory, name);
                File.WriteAllBytes(path, new byte[1000]);
                File.SetLastWriteTimeUtc(path, packageHarness.Clock.UtcNow.UtcDateTime.AddDays(-days));
                return path;
            }
        }
    }
}
