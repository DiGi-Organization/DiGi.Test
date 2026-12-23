using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that fifty jobs that start together share one download, and that a later start of the tray needs none.
        /// </summary>
        [Fact]
        public async Task NodeArtifactCache_Shared()
        {
            using ArtifactHarness artifactHarness = new();
            string sha256 = artifactHarness.Offer(RandomBytes(200_000), NodeArtifactKind.File);
            NodeArtifactCache nodeArtifactCache = artifactHarness.Cache();

            await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => openAsync(nodeArtifactCache))));
            await openAsync(artifactHarness.Cache());

            Assert.Equal([0], artifactHarness.Offsets);
            Assert.Equal([artifactHarness.StoredPath(sha256)], Directory.GetFiles(artifactHarness.ArtifactsPath));

            async Task openAsync(NodeArtifactCache nodeArtifactCache_Open)
            {
                (FileStream? fileStream, NodeWorkerOutcome? nodeWorkerOutcome) = await nodeArtifactCache_Open.OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, new NodeJobToken("token"));
                Assert.Null(nodeWorkerOutcome);
                using (fileStream)
                {
                    Assert.Equal(artifactHarness.Files[sha256].Length, fileStream!.Length);
                }
            }
        }

        /// <summary>
        /// Verifies that a download goes on after a restart of the tray that cleaned its folder, and begins again when the server stores the file differently by then or the tag is lost.
        /// </summary>
        [Fact]
        public async Task NodeArtifactCache_Continues()
        {
            foreach ((bool isChanged, bool isTagLost, long[] offsets) in new (bool, bool, long[])[] { (false, false, [0, 100_000]), (true, false, [0, 100_000]), (false, true, [0, 0]) })
            {
                using ArtifactHarness artifactHarness = new();
                byte[] bytes = RandomBytes(200_000);
                string sha256 = artifactHarness.Offer(bytes, NodeArtifactKind.File);
                artifactHarness.Cuts.Enqueue(100_000);
                using CancellationTokenSource cancellationTokenSource = new();
                artifactHarness.Requesting = x =>
                {
                    if (x == 2)
                    {
                        cancellationTokenSource.Cancel();
                        cancellationTokenSource.Token.ThrowIfCancellationRequested();
                    }
                };

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => artifactHarness.Cache().OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, new NodeJobToken("token"), cancellationTokenSource.Token));
                new NodeJobStore(artifactHarness.DirectoryPath).Clean();
                Assert.Equal(100_000, new FileInfo(artifactHarness.StoredPath(sha256, ".partial")).Length);
                Assert.False(File.Exists(artifactHarness.StoredPath(sha256)));

                if (isChanged)
                {
                    using MemoryStream memoryStream = new();
                    using (System.IO.Compression.GZipStream gZipStream = new(memoryStream, System.IO.Compression.CompressionLevel.NoCompression, true))
                    {
                        gZipStream.Write(bytes);
                    }

                    artifactHarness.Files[sha256] = memoryStream.ToArray();
                }

                if (isTagLost)
                {
                    File.Delete(artifactHarness.StoredPath(sha256, ".etag"));
                }

                artifactHarness.Requesting = null;
                (FileStream? fileStream, _) = await artifactHarness.Cache().OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, new NodeJobToken("token"));
                fileStream!.Dispose();

                Assert.Equal(offsets, artifactHarness.Offsets);
                Assert.Equal(artifactHarness.Files[sha256], File.ReadAllBytes(artifactHarness.StoredPath(sha256)));
                Assert.Single(Directory.GetFiles(artifactHarness.ArtifactsPath));
            }
        }

        /// <summary>
        /// Verifies that a file gets its name only when its content has the id: another content is fetched again, and one that stays wrong, belongs to the other kind or cannot be unpacked ends the job.
        /// </summary>
        [Fact]
        public async Task NodeArtifactCache_WrongContent()
        {
            using ArtifactHarness artifactHarness = new();
            string sha256 = artifactHarness.Offer(RandomBytes(5000), NodeArtifactKind.File);
            byte[] bytes = artifactHarness.Files[sha256];

            foreach (byte[] bytes_Wrong in new byte[][] { ArtifactFile(RandomBytes(5000, 2)), RandomBytes(5000), bytes[..^100], [] })
            {
                artifactHarness.Files[sha256] = bytes_Wrong;
                await failsAsync(NodeArtifactKind.File, 3);
            }

            artifactHarness.Files[sha256] = bytes;
            await failsAsync(NodeArtifactKind.Object, 3);

            // Wrong once.
            artifactHarness.Files[sha256] = ArtifactFile([1]);
            artifactHarness.Requesting = x => artifactHarness.Files[sha256] = x == artifactHarness.Offsets.Count + 1 && artifactHarness.Offsets.Count == 0 ? ArtifactFile([1]) : bytes;
            (FileStream? fileStream, _) = await artifactHarness.Cache().OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, new NodeJobToken("token"));
            fileStream!.Dispose();
            Assert.Equal(bytes, File.ReadAllBytes(artifactHarness.StoredPath(sha256)));

            async Task failsAsync(NodeArtifactKind nodeArtifactKind, int downloads)
            {
                artifactHarness.Offsets.Clear();
                (FileStream? fileStream_Wrong, NodeWorkerOutcome? nodeWorkerOutcome) = await artifactHarness.Cache().OpenAsync(Guid.NewGuid(), sha256, nodeArtifactKind, null, new NodeJobToken("token"));
                Assert.Null(fileStream_Wrong);
                Assert.Equal((NodeJobReason.Crash, "ArtifactDownload"), (nodeWorkerOutcome!.Reason, nodeWorkerOutcome.ErrorType));
                Assert.Equal(downloads, artifactHarness.Offsets.Count);
                Assert.False(File.Exists(artifactHarness.StoredPath(sha256)));
                artifactHarness.Offsets.Clear();
            }
        }

        /// <summary>
        /// Verifies that a download whose token was replaced waits for the next one and goes on where it stopped, that a server that takes no token at all ends it, and that a file the server does not have or an id that is none ends it at once.
        /// </summary>
        [Fact]
        public async Task NodeArtifactCache_Tokens()
        {
            using ArtifactHarness artifactHarness = new();
            string sha256 = artifactHarness.Offer(RandomBytes(200_000), NodeArtifactKind.File);
            NodeArtifactCache nodeArtifactCache = artifactHarness.Cache();
            NodeJobToken nodeJobToken = new(null);

            // The claim after a restart has no token until the job is resumed.
            Task<(FileStream? FileStream, NodeWorkerOutcome? NodeWorkerOutcome)> task = nodeArtifactCache.OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, nodeJobToken);
            await Task.Delay(50);
            Assert.Equal(0, artifactHarness.Requests);

            // The renewal arrives while the first part is on its way.
            artifactHarness.Cuts.Enqueue(100_000);
            artifactHarness.Requesting = x => artifactHarness.Token = x == 1 ? "token" : "token_New";
            nodeJobToken.Set("token");
            await UntilAsync(() => artifactHarness.Requests == 2);
            await Task.Delay(50);
            Assert.False(task.IsCompleted);
            Assert.Equal(2, artifactHarness.Requests);

            nodeJobToken.Set("token_New");
            (FileStream? fileStream, NodeWorkerOutcome? nodeWorkerOutcome) = await task;
            fileStream!.Dispose();
            Assert.Null(nodeWorkerOutcome);
            Assert.Equal([0, 100_000], artifactHarness.Offsets);

            // Every token is refused, however new.
            string sha256_Refused = artifactHarness.Offer([1], NodeArtifactKind.File);
            artifactHarness.Token = "none";
            int requests = artifactHarness.Requests;
            artifactHarness.Requesting = x => ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(5); nodeJobToken.Set("token_" + x); });
            Assert.Equal("ArtifactDownload", (await nodeArtifactCache.OpenAsync(Guid.NewGuid(), sha256_Refused, NodeArtifactKind.File, null, nodeJobToken)).NodeWorkerOutcome?.ErrorType);
            Assert.Equal(10, artifactHarness.Requests - requests);

            artifactHarness.Token = "token";
            artifactHarness.Requesting = null;
            requests = artifactHarness.Requests;
            Assert.Equal(NodeJobReason.ArtifactMissing, (await nodeArtifactCache.OpenAsync(Guid.NewGuid(), new string('0', 64), NodeArtifactKind.File, null, new NodeJobToken("token"))).NodeWorkerOutcome?.Reason);
            Assert.Equal(1, artifactHarness.Requests - requests);
            foreach (string? sha256_Wrong in new string?[] { null, "../../a", sha256.ToUpperInvariant(), sha256[1..] })
            {
                Assert.Equal(NodeJobReason.PackageRejected, (await nodeArtifactCache.OpenAsync(Guid.NewGuid(), sha256_Wrong, NodeArtifactKind.File, null, new NodeJobToken("token"))).NodeWorkerOutcome?.Reason);
            }

            Assert.Equal(1, artifactHarness.Requests - requests);
        }

        /// <summary>
        /// Verifies that a job that waits for a token does not hold up another one that needs the same file, and gets the file from it without a token of its own.
        /// </summary>
        [Fact]
        public async Task NodeArtifactCache_WaitingJob()
        {
            using ArtifactHarness artifactHarness = new();
            string sha256 = artifactHarness.Offer(RandomBytes(1000), NodeArtifactKind.File);
            NodeArtifactCache nodeArtifactCache = artifactHarness.Cache();
            NodeJobToken nodeJobToken = new("old");
            Task<(FileStream? FileStream, NodeWorkerOutcome? NodeWorkerOutcome)> task = nodeArtifactCache.OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, nodeJobToken);
            await UntilAsync(() => artifactHarness.Requests == 1);

            (FileStream? fileStream, _) = await nodeArtifactCache.OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, new NodeJobToken("token")).WaitAsync(TimeSpan.FromSeconds(5));
            fileStream!.Dispose();
            Assert.False(task.IsCompleted);

            nodeJobToken.Set("new");
            (fileStream, _) = await task;
            fileStream!.Dispose();
            Assert.Equal(2, artifactHarness.Requests);
        }

        /// <summary>
        /// Verifies that a download keeps the cache inside its share, not only the daily sweep, and that a program that holds the new file for a moment does not end the job.
        /// </summary>
        [Fact]
        public async Task NodeArtifactCache_ShareAndLock()
        {
            using ArtifactHarness artifactHarness = new();
            string sha256 = artifactHarness.Offer(RandomBytes(1000), NodeArtifactKind.File);
            Directory.CreateDirectory(artifactHarness.ArtifactsPath);
            string path_Old = Path.Combine(artifactHarness.ArtifactsPath, "old.gz");
            using (FileStream fileStream_Old = new(path_Old, FileMode.Create))
            {
                fileStream_Old.SetLength(900L * 1024 * 1024);
            }

            artifactHarness.Settings.ArtifactCacheGiB = 1;

            // A folder of that name keeps the file from getting it, as a scanner would.
            string path = artifactHarness.StoredPath(sha256);
            artifactHarness.Requesting = _ => Directory.CreateDirectory(path);
            Task<(FileStream? FileStream, NodeWorkerOutcome? NodeWorkerOutcome)> task = artifactHarness.Cache().OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, new NodeJobToken("token"));
            await UntilAsync(() => artifactHarness.Requests == 1);
            await Task.Delay(250);
            Assert.False(task.IsCompleted);
            Directory.Delete(path);

            (FileStream? fileStream, _) = await task;
            fileStream!.Dispose();
            Assert.False(File.Exists(path_Old));

            // A sweep takes only the name of a file a job reads: the job reads on.
            NodeArtifactCache nodeArtifactCache = artifactHarness.Cache();
            (fileStream, _) = await nodeArtifactCache.OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, new NodeJobToken("token"));
            using (fileStream)
            {
                nodeArtifactCache.Sweep(1024L * 1024 * 1024);
                Assert.False(File.Exists(path));
                Assert.Equal(sha256, await Query.ArtifactSha256Async(fileStream!, NodeArtifactKind.File));
            }
        }

        /// <summary>
        /// Verifies what the sweep deletes: what nobody used for 30 days, unfinished downloads after 7, then those used longest ago for the share of the cache and for the disk space of the whole tray, but no file another program holds.
        /// </summary>
        [Fact]
        public void NodeArtifactCache_Sweep()
        {
            const long gibibyte = 1024L * 1024 * 1024;
            using ArtifactHarness artifactHarness = new();
            string[] names = ["old.gz", "old.partial", "old.etag", "new.partial", "first.gz", "second.gz", "third.gz", "last.gz"];
            double[] days = [31, 8, 8, 6, 20, 10, 5, 0];
            Directory.CreateDirectory(artifactHarness.ArtifactsPath);
            for (int i = 0; i < names.Length; i++)
            {
                string path = Path.Combine(artifactHarness.ArtifactsPath, names[i]);
                File.WriteAllBytes(path, new byte[1000]);
                File.SetLastWriteTimeUtc(path, artifactHarness.Clock.UtcNow.UtcDateTime.AddDays(-days[i]));
            }

            NodeArtifactCache nodeArtifactCache = artifactHarness.Cache();
            artifactHarness.Settings.ArtifactCacheGiB = 1;
            nodeArtifactCache.Sweep();
            Assert.Equal(names[3..], left());

            // Five files of 1,000 bytes: room for 3,500 is made by deleting two.
            nodeArtifactCache.Sweep(gibibyte - 3500);
            Assert.Equal(["new.partial", "third.gz", "last.gz"], left());

            // The folders of the jobs count too, and the cache gives way to them.
            artifactHarness.Settings.ArtifactCacheGiB = 5;
            artifactHarness.Settings.MaxDataDiskGiB = 1;
            string directory_Job = Directory.CreateDirectory(Path.Combine(artifactHarness.DirectoryPath, "jobs", "a", "inputs")).FullName;
            File.WriteAllBytes(Path.Combine(directory_Job, "0"), new byte[2000]);
            Assert.True(nodeArtifactCache.TryMakeSpace(gibibyte - 5000));
            Assert.Equal(["new.partial", "third.gz", "last.gz"], left());
            Assert.True(nodeArtifactCache.TryMakeSpace(gibibyte - 4999));
            Assert.Equal(["new.partial", "last.gz"], left());

            // The outputs the server refused go once the cache cannot give enough, not before.
            string directory_Rejected = Directory.CreateDirectory(Path.Combine(artifactHarness.DirectoryPath, "outbox", "rejected", "a")).FullName;
            File.WriteAllBytes(Path.Combine(directory_Rejected, "0.1.gz"), new byte[500]);
            Assert.True(nodeArtifactCache.TryMakeSpace(gibibyte - 4500));
            Assert.True(Directory.Exists(directory_Rejected));

            using (new FileStream(Path.Combine(artifactHarness.ArtifactsPath, "last.gz"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.True(nodeArtifactCache.TryMakeSpace(gibibyte - 4000));
                Assert.False(Directory.Exists(directory_Rejected));
                Assert.False(nodeArtifactCache.TryMakeSpace(gibibyte));
                Assert.Equal(["new.partial", "last.gz"], left());
            }

            string[] left()
            {
                return [.. names.Where(x => File.Exists(Path.Combine(artifactHarness.ArtifactsPath, x)))];
            }
        }

        /// <summary>
        /// Verifies that a folder that leads somewhere else is not used, and that a full disk ends the job before anything is downloaded.
        /// </summary>
        [Fact]
        public async Task NodeArtifactCache_Folder()
        {
            using ArtifactHarness artifactHarness = new();
            string sha256 = artifactHarness.Offer([1], NodeArtifactKind.File);
            string directory_Outside = Directory.CreateDirectory(Path.Combine(artifactHarness.DirectoryPath, "outside")).FullName;
            string path_Outside = Path.Combine(directory_Outside, "mine.gz");
            File.WriteAllText(path_Outside, "mine");
            File.SetLastWriteTimeUtc(path_Outside, artifactHarness.Clock.UtcNow.UtcDateTime.AddDays(-100));
            await JunctionAsync(artifactHarness.ArtifactsPath, directory_Outside);

            Assert.Equal("ArtifactCache", await errorAsync());
            artifactHarness.Cache().Sweep();
            Assert.Equal([path_Outside], Directory.GetFiles(directory_Outside));
            Directory.Delete(artifactHarness.ArtifactsPath);

            artifactHarness.Settings.MinFreeDiskGiB = 1_000_000;
            Assert.Equal("DiskSpace", await errorAsync());
            Assert.Equal(0, artifactHarness.Requests);

            artifactHarness.Settings.MinFreeDiskGiB = 0;
            Assert.Null(await errorAsync());

            async Task<string?> errorAsync()
            {
                (FileStream? fileStream, NodeWorkerOutcome? nodeWorkerOutcome) = await artifactHarness.Cache().OpenAsync(Guid.NewGuid(), sha256, NodeArtifactKind.File, null, new NodeJobToken("token"));
                fileStream?.Dispose();
                return nodeWorkerOutcome?.ErrorType;
            }
        }
    }
}
