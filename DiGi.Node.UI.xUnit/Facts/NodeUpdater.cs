using DiGi.Node.Classes;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A higher version is downloaded, checked and ready, the new <c>Update.exe</c> comes with it, and a second look downloads nothing again. The package of a run before is used without a download.
        /// </summary>
        [Fact]
        public async Task NodeUpdater_HigherVersionIsReady()
        {
            using UpdatePlace updatePlace = new();
            updatePlace.Offer("0.1.1");
            using NodeUpdater nodeUpdater = updatePlace.Updater();
            int changes = 0;
            nodeUpdater.Changed += (_, _) => changes++;

            Assert.True(await nodeUpdater.CheckAsync());
            Assert.True(await nodeUpdater.CheckAsync());

            Assert.Equal(("0.1.1", 1), (nodeUpdater.ReadyVersion, changes));
            Assert.Equal(["release-index.json", "DiGi.Node-0.1.1-stable-full.nupkg", "release-index.json"], updatePlace.Routes);
            Assert.Equal(["DiGi.Node-0.1.1-stable-full.nupkg"], updatePlace.PackageNames());
            Assert.Equal("updater 0.1.1", File.ReadAllText(updatePlace.UpdateExePath));

            updatePlace.Routes.Clear();
            using NodeUpdater nodeUpdater_Later = updatePlace.Updater();
            Assert.True(await nodeUpdater_Later.CheckAsync());
            Assert.Equal("0.1.1", nodeUpdater_Later.ReadyVersion);
            Assert.Equal(["release-index.json"], updatePlace.Routes);
        }

        /// <summary>
        /// What is refused whatever the server says (09 §5): nothing is downloaded and nothing is ready.
        /// </summary>
        /// <param name="kind">What is wrong with the release.</param>
        [Theory]
        [InlineData("lower")]
        [InlineData("another key")]
        [InlineData("another purpose")]
        [InlineData("changed after signing")]
        [InlineData("not an index")]
        [InlineData("not JSON")]
        [InlineData("no files")]
        [InlineData("feed of another application")]
        [InlineData("feed without SHA-256")]
        [InlineData("feed with an address")]
        [InlineData("feed with a path")]
        [InlineData("feed of another version")]
        [InlineData("feed with a higher delta")]
        [InlineData("damaged feed")]
        public async Task NodeUpdater_RefusesTheIndex(string kind)
        {
            using UpdatePlace updatePlace = new("0.1.5");
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            switch (kind)
            {
                case "lower":
                    updatePlace.Offer("0.1.4");
                    break;

                case "another key":
                    updatePlace.Offer("0.1.6", eCDsa: eCDsa);
                    break;

                case "another purpose":
                    updatePlace.Offer("0.1.6", purpose: "digi-node-keys");
                    break;

                case "changed after signing":
                    updatePlace.Offer("0.1.6");
                    NodeSignedContent nodeSignedContent = new((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(updatePlace.Index!)!);
                    updatePlace.Offer("0.1.7");
                    NodeSignedContent nodeSignedContent_Other = new((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(updatePlace.Index!)!);
                    updatePlace.Index = Core.Convert.ToSystem_String(new NodeSignedContent(nodeSignedContent_Other.Content, nodeSignedContent.Signature));
                    break;

                case "not an index":
                    updatePlace.Index = "{}";
                    break;

                case "not JSON":
                    updatePlace.Index = "<html>";
                    break;

                case "no files":
                    updatePlace.Offer("0.1.6", func_Files: _ => []);
                    break;

                case "feed of another application":
                    updatePlace.Offer("0.1.6", func_Feed: x => x.Replace("\"PackageId\":\"DiGi.Node\"", "\"PackageId\":\"Other\""));
                    break;

                case "feed without SHA-256":
                    updatePlace.Offer("0.1.6", func_Feed: x => x.Replace("SHA256", "SHA255"));
                    break;

                case "feed with an address":
                    updatePlace.Offer("0.1.6", func_Feed: x => x.Replace("\"FileName\":\"", "\"FileName\":\"https://example.com/"));
                    break;

                case "feed with a path":
                    updatePlace.Offer("0.1.6", func_Feed: x => x.Replace("\"FileName\":\"", "\"FileName\":\"../"));
                    break;

                case "feed of another version":
                    updatePlace.Offer("0.1.6", func_Feed: x => x.Replace("0.1.6", "0.1.7"));
                    break;

                case "feed with a higher delta":
                    updatePlace.Offer("0.1.6", func_Feed: x => x.Replace("]}", "," + UpdatePlace.Asset("0.1.9", "Delta", [1]) + "]}"));
                    break;

                case "damaged feed":
                    updatePlace.Offer("0.1.6", func_Feed: x => x[..20]);
                    break;
            }

            using NodeUpdater nodeUpdater = updatePlace.Updater();
            Assert.False(await nodeUpdater.CheckAsync());

            Assert.Null(nodeUpdater.ReadyVersion);
            Assert.Equal(["release-index.json"], updatePlace.Routes);
            Assert.Equal(["DiGi.Node-0.1.5-stable-full.nupkg"], updatePlace.PackageNames());
        }

        /// <summary>
        /// The installed version is no update, and neither is a server without a release. Both are normal, so the next look is the usual one.
        /// </summary>
        /// <param name="isPublished">Whether the server has a release.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NodeUpdater_NothingNewer(bool isPublished)
        {
            using UpdatePlace updatePlace = new();
            if (isPublished)
            {
                updatePlace.Offer("0.1.0");
            }

            using NodeUpdater nodeUpdater = updatePlace.Updater();
            Assert.True(await nodeUpdater.CheckAsync());
            Assert.Null(nodeUpdater.ReadyVersion);

            // The server has named a version its index does not hold yet: tried again soon.
            nodeUpdater.Request("0.1.1");
            Assert.False(await nodeUpdater.CheckAsync());
            updatePlace.Offer("0.1.1");
            Assert.True(await nodeUpdater.CheckAsync());
            Assert.Equal("0.1.1", nodeUpdater.ReadyVersion);
        }

        /// <summary>
        /// Once a version is ready, an older index with a genuine signature does not take it back, and a higher one replaces it.
        /// </summary>
        [Fact]
        public async Task NodeUpdater_NeverGoesBack()
        {
            using UpdatePlace updatePlace = new();
            using NodeUpdater nodeUpdater = updatePlace.Updater();
            foreach ((string version, string expected) in new[] { ("0.1.2", "0.1.2"), ("0.1.1", "0.1.2"), ("0.1.3", "0.1.3") })
            {
                updatePlace.Offer(version);
                Assert.True(await nodeUpdater.CheckAsync());
                Assert.Equal(expected, nodeUpdater.ReadyVersion);
            }

            Assert.Equal(["DiGi.Node-0.1.3-stable-full.nupkg"], updatePlace.PackageNames());
        }

        /// <summary>
        /// A full package that is not the one of the index is refused: bytes that differ from the feed, and a package the feed agrees with but whose contents the index does not. <c>Update.exe</c> and the package of the installed version stay as they were, so the next update can be a delta.
        /// </summary>
        /// <param name="isFeedRight">Whether the feed holds the hash of the wrong package.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NodeUpdater_RefusesAWrongPackage(bool isFeedRight)
        {
            using UpdatePlace updatePlace = new();
            byte[] bytes = UpdatePlace.Package("0.1.1", ("lib/app/evil.dll", "evil"));
            if (isFeedRight)
            {
                updatePlace.Offer("0.1.1", bytes_Package: bytes);
            }
            else
            {
                updatePlace.Offer("0.1.1");
                bytes = [.. updatePlace.Files["DiGi.Node-0.1.1-stable-full.nupkg"]];
                bytes[^1] ^= 1;
                updatePlace.Files["DiGi.Node-0.1.1-stable-full.nupkg"] = bytes;
            }

            using NodeUpdater nodeUpdater = updatePlace.Updater();
            Assert.False(await nodeUpdater.CheckAsync());
            Assert.Null(nodeUpdater.ReadyVersion);
            Assert.Equal(["DiGi.Node-0.1.0-stable-full.nupkg"], updatePlace.PackageNames());
            Assert.Equal("updater 0.1.0", File.ReadAllText(updatePlace.UpdateExePath));
        }

        /// <summary>
        /// A package left by an earlier run is checked: a damaged or foreign one is downloaded again.
        /// </summary>
        /// <param name="isPackage">Whether the file is a package at all.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NodeUpdater_ChecksAPackageOnTheDisk(bool isPackage)
        {
            using UpdatePlace updatePlace = new();
            updatePlace.Offer("0.1.1");
            string path = Path.Combine(updatePlace.PackagesPath, "DiGi.Node-0.1.1-stable-full.nupkg");
            File.WriteAllBytes(path, isPackage ? UpdatePlace.Package("0.1.1", ("lib/app/evil.dll", "evil")) : [1, 2, 3]);

            using NodeUpdater nodeUpdater = updatePlace.Updater();
            Assert.True(await nodeUpdater.CheckAsync());
            Assert.Equal("0.1.1", nodeUpdater.ReadyVersion);
            Assert.Equal(updatePlace.Files["DiGi.Node-0.1.1-stable-full.nupkg"], File.ReadAllBytes(path));
        }

        /// <summary>
        /// A package rebuilt from a delta is used when its files are those of the index, though its bytes differ. One with another file is refused before its <c>Update.exe</c> is taken, and the full package comes instead.
        /// </summary>
        /// <param name="isRight">Whether the rebuilt package holds the released files.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NodeUpdater_Delta(bool isRight)
        {
            using UpdatePlace updatePlace = new();
            updatePlace.Offer("0.1.1", bytes_Delta: [1, 2, 3]);
            byte[] bytes_Rebuilt = isRight ? UpdatePlace.Package("0.1.1", System.IO.Compression.CompressionLevel.NoCompression) : UpdatePlace.Package("0.1.1", ("Squirrel.exe", "evil"));
            Assert.NotEqual(updatePlace.Files["DiGi.Node-0.1.1-stable-full.nupkg"], bytes_Rebuilt);
            updatePlace.Rebuild(bytes_Rebuilt);

            using NodeUpdater nodeUpdater = updatePlace.Updater();
            Assert.True(await nodeUpdater.CheckAsync());

            Assert.Equal("0.1.1", nodeUpdater.ReadyVersion);
            List<string> routes = ["release-index.json", "DiGi.Node-0.1.1-stable-delta.nupkg"];
            Assert.Equal(isRight ? routes : [.. routes, "DiGi.Node-0.1.1-stable-full.nupkg"], updatePlace.Routes);
            Assert.Equal(isRight ? bytes_Rebuilt : updatePlace.Files["DiGi.Node-0.1.1-stable-full.nupkg"], File.ReadAllBytes(Path.Combine(updatePlace.PackagesPath, "DiGi.Node-0.1.1-stable-full.nupkg")));
            Assert.Equal("updater 0.1.1", File.ReadAllText(updatePlace.UpdateExePath));
            Assert.Equal(["DiGi.Node-0.1.1-stable-full.nupkg"], updatePlace.PackageNames());
        }

        /// <summary>
        /// A download that breaks or stalls goes on where it stopped. One that gets nowhere is given up and leaves nothing half done.
        /// </summary>
        /// <param name="kind">What happens to the download.</param>
        /// <param name="expected">Whether the update gets ready.</param>
        [Theory]
        [InlineData("breaks", true)]
        [InlineData("stalls", true)]
        [InlineData("no ranges", true)]
        [InlineData("dead", false)]
        [InlineData("missing", false)]
        [InlineData("too long", false)]
        public async Task NodeUpdater_BrokenDownload(string kind, bool expected)
        {
            using UpdatePlace updatePlace = new();
            updatePlace.Offer("0.1.1");
            string name = "DiGi.Node-0.1.1-stable-full.nupkg";
            byte[] bytes = updatePlace.Files[name];
            updatePlace.Func = (route, offset) =>
            {
                if (route != name)
                {
                    return null;
                }

                int requests = updatePlace.Routes.Count(x => x == name);
                switch (kind)
                {
                    case "dead":
                        throw new HttpRequestException("No network.");

                    case "missing":
                        return new HttpResponseMessage(HttpStatusCode.NotFound);

                    case "too long":
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SilentStream([.. bytes, 1], false)) };

                    case "no ranges" when requests == 2:
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

                    default:
                        return requests == 1 ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SilentStream(bytes[..(bytes.Length / 2)], kind == "stalls")) } : null;
                }
            };

            using NodeUpdater nodeUpdater = updatePlace.Updater();
            Assert.Equal(expected, await nodeUpdater.CheckAsync());

            Assert.Equal(expected ? "0.1.1" : null, nodeUpdater.ReadyVersion);
            Assert.Equal([expected ? name : "DiGi.Node-0.1.0-stable-full.nupkg"], updatePlace.PackageNames());
            Assert.Empty(Directory.GetFiles(updatePlace.PackagesPath, "*.partial"));
            if (kind is "breaks" or "stalls")
            {
                Assert.Equal(bytes.Length / 2, updatePlace.Offsets[^1]);
            }
        }

        /// <summary>
        /// The end of the tray stops a download at once, and the package of the installed version stays.
        /// </summary>
        [Fact]
        public async Task NodeUpdater_Canceled()
        {
            using UpdatePlace updatePlace = new();
            updatePlace.Offer("0.1.1");
            using CancellationTokenSource cancellationTokenSource = new();
            updatePlace.Func = (route, offset) =>
            {
                if (route == "release-index.json")
                {
                    return null;
                }

                cancellationTokenSource.CancelAfter(50);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SilentStream([1, 2, 3], true)) };
            };

            using NodeUpdater nodeUpdater = updatePlace.Updater(TimeSpan.FromMinutes(1));
            await nodeUpdater.RunAsync(cancellationTokenSource.Token).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(nodeUpdater.ReadyVersion);
            Assert.Equal(["DiGi.Node-0.1.0-stable-full.nupkg"], updatePlace.PackageNames());
        }

        /// <summary>
        /// The rhythm: a look at the start, then after four hours, or sooner when the server names a higher version, once for each. After failures the pause grows from about a minute to an hour.
        /// </summary>
        [Fact]
        public async Task NodeUpdater_Rhythm()
        {
            using UpdatePlace updatePlace = new();
            using CancellationTokenSource cancellationTokenSource = new();
            List<TimeSpan> delays = [];
            SemaphoreSlim semaphoreSlim = new(0);
            using NodeUpdater nodeUpdater = updatePlace.Updater(null, (delay, cancellationToken) =>
            {
                delays.Add(delay);
                semaphoreSlim.Release();

                // Failures go on at once, eight of them; the pause of four hours never ends by itself.
                return delay < TimeSpan.FromHours(2) && delays.Count < 10 ? Task.CompletedTask : Task.Delay(Timeout.Infinite, cancellationToken);
            });

            Task task = nodeUpdater.RunAsync(cancellationTokenSource.Token);
            await Next();
            Assert.InRange(Assert.Single(delays), Timing.UpdateCheck, Timing.UpdateCheck * 1.1);

            nodeUpdater.Request("0.1.0");
            nodeUpdater.Request("0.0.9");
            nodeUpdater.Request(null);
            nodeUpdater.Request("nonsense");
            Assert.False(await semaphoreSlim.WaitAsync(200));

            updatePlace.Offer("0.1.1");
            nodeUpdater.Request("0.1.1");
            await Next();
            Assert.Equal("0.1.1", nodeUpdater.ReadyVersion);
            Assert.InRange(delays[^1], Timing.UpdateCheck, Timing.UpdateCheck * 1.1);
            nodeUpdater.Request("0.1.1");
            Assert.False(await semaphoreSlim.WaitAsync(200));

            updatePlace.Index = "<html>";
            nodeUpdater.Request("0.1.2");
            for (int i = 0; i < 8; i++)
            {
                await Next();
            }

            Assert.InRange(delays[2], TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));
            Assert.InRange(delays[3], TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));
            Assert.InRange(delays[9], TimeSpan.FromMinutes(30), TimeSpan.FromHours(1));

            await cancellationTokenSource.CancelAsync();
            await task.WaitAsync(TimeSpan.FromSeconds(10));

            async Task Next()
            {
                Assert.True(await semaphoreSlim.WaitAsync(TimeSpan.FromSeconds(10)));
            }
        }

        /// <summary>
        /// Without a release key in the program nobody is asked.
        /// </summary>
        [Fact]
        public async Task NodeUpdater_NoKey()
        {
            using UpdatePlace updatePlace = new();
            updatePlace.Offer("0.1.1");
            using NodeUpdater nodeUpdater = updatePlace.Updater(packageKeys: []);
            await nodeUpdater.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(updatePlace.Routes);
        }

        /// <summary>
        /// A package is the released one only with exactly the files of the index.
        /// </summary>
        /// <param name="kind">How the package differs.</param>
        /// <param name="expected">The start of the reason, or null.</param>
        [Theory]
        [InlineData("same", null)]
        [InlineData("another compression", null)]
        [InlineData("changed", "The package holds another file")]
        [InlineData("same size", "The package holds another file")]
        [InlineData("extra", "The package holds a file that is not")]
        [InlineData("twice", "The package holds a file that is not")]
        [InlineData("other case", "The package holds a file that is not")]
        [InlineData("missing", "The package misses files")]
        [InlineData("no package", "The package cannot be read")]
        [InlineData("no file", "The package cannot be read")]
        [InlineData("empty index", "The index lists no files")]
        public async Task ReleasePackageRejectionMessage(string kind, string? expected)
        {
            using UpdatePlace updatePlace = new();
            string path = Path.Combine(updatePlace.PackagesPath, "a.nupkg");
            List<PackageFile> packageFiles = UpdatePlace.PackageFiles(UpdatePlace.Package("0.1.1"));
            File.WriteAllBytes(path, kind switch
            {
                "another compression" => UpdatePlace.Package("0.1.1", System.IO.Compression.CompressionLevel.NoCompression),
                "changed" => UpdatePlace.Package("0.1.1", ("lib/app/a.dll", new string('b', 5000))),
                "same size" => UpdatePlace.Package("0.1.1", ("lib/app/a.dll", "library 0.1.2")),
                "extra" => UpdatePlace.Package("0.1.1", ("lib/app/b.dll", "b")),
                "twice" => UpdatePlace.Package("0.1.1", ("+lib/app/a.dll", "library 0.1.1")),
                "other case" => UpdatePlace.Package("0.1.1", ("lib/app/A.dll", "library 0.1.1")),
                "no package" => [1, 2, 3],
                _ => UpdatePlace.Package("0.1.1"),
            });

            switch (kind)
            {
                case "missing":
                    packageFiles.Add(new PackageFile("lib/app/c.dll", new string('0', 64), 1));
                    break;

                case "no file":
                    File.Delete(path);
                    break;

                case "empty index":
                    packageFiles.Clear();
                    break;
            }

            string? message = await Query.ReleasePackageRejectionMessageAsync(path, packageFiles);
            Assert.Equal(expected is null, message is null);
            Assert.StartsWith(expected ?? string.Empty, message ?? string.Empty);
        }

        /// <summary>
        /// Verifies where updates come from, and that a program that was not installed looks for none.
        /// </summary>
        [Fact]
        public void ReleaseFeedUri()
        {
            Assert.Equal(new Uri(DiGi.Node.Constants.Default.NodeWebAPIUri), Query.NodeServerUri());
            Assert.Equal(Query.NodeServerUri().Host, Query.ReleaseFeedUri().Host);
            Assert.EndsWith("/node/releases/", Query.ReleaseFeedUri().AbsoluteUri);
            Assert.Null(Create.NodeUpdater());
        }
    }
}
