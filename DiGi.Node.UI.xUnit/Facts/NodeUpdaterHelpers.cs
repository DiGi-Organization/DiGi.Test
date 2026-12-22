using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Velopack.Locators;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// An installed application in a folder of its own, with a release key of its own and a server that breaks on demand.
        /// </summary>
        private sealed class UpdatePlace : IDisposable
        {
            private readonly ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            private readonly string version;

            public UpdatePlace(string version = "0.1.0")
            {
                this.version = version;
                Directory.CreateDirectory(PackagesPath);
                File.WriteAllBytes(Path.Combine(PackagesPath, $"DiGi.Node-{version}-stable-full.nupkg"), Package(version));
                File.WriteAllText(Path.Combine(DirectoryPath, "Update.exe"), "updater " + version);
            }

            public string DirectoryPath { get; } = NewNodeDirectory();

            public Dictionary<string, byte[]> Files { get; } = [];

            /// <summary>Answers instead of the server, given the file and the offset; null leaves it to the server.</summary>
            public Func<string, long, HttpResponseMessage?>? Func { get; set; }

            public string? Index { get; set; }

            public List<long> Offsets { get; } = [];

            public string PackagesPath => Path.Combine(DirectoryPath, "packages");

            public List<string> Routes { get; } = [];

            public string UpdateExePath { get; private set; } = string.Empty;

            public static string Asset(string version, string type, byte[] bytes)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{{\"PackageId\":\"DiGi.Node\",\"Version\":\"{version}\",\"Type\":\"{type}\",\"FileName\":\"DiGi.Node-{version}-stable-{type.ToLowerInvariant()}.nupkg\",\"SHA1\":\"\",\"SHA256\":\"{System.Convert.ToHexString(SHA256.HashData(bytes))}\",\"Size\":{bytes.Length}}}");
            }

            public static byte[] Package(string version, params (string Path, string Text)[] files)
            {
                return Package(version, CompressionLevel.Optimal, files);
            }

            /// <summary>A package as Velopack makes it. A given file replaces the one of the same name; with a plus in front it is added a second time.</summary>
            public static byte[] Package(string version, CompressionLevel compressionLevel, params (string Path, string Text)[] files)
            {
                List<(string Path, string Text)> entries =
                [
                    ("DiGi.Node.nuspec", $"<?xml version=\"1.0\" encoding=\"utf-8\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd\"><metadata><id>DiGi.Node</id><title>DiGi Node</title><description>DiGi Node</description><authors>DiGi</authors><version>{version}</version><channel>stable</channel><mainExe>DiGi.Node.UI.exe</mainExe><os>win</os><rid>win-x64</rid></metadata></package>"),
                    ("Squirrel.exe", "updater " + version),
                    ("lib/app/a.dll", "library " + version),
                ];
                foreach ((string path, string text) in files)
                {
                    entries.RemoveAll(x => x.Path == path);
                    entries.Add((path.TrimStart('+'), text));
                }

                using MemoryStream memoryStream = new();
                using (ZipArchive zipArchive = new(memoryStream, ZipArchiveMode.Create, true))
                {
                    foreach ((string path, string text) in entries)
                    {
                        using Stream stream = zipArchive.CreateEntry(path, compressionLevel).Open();
                        stream.Write(Encoding.UTF8.GetBytes(text));
                    }
                }

                return memoryStream.ToArray();
            }

            public static List<PackageFile> PackageFiles(byte[] bytes)
            {
                using ZipArchive zipArchive = new(new MemoryStream(bytes), ZipArchiveMode.Read);
                List<PackageFile> result = [];
                foreach (ZipArchiveEntry zipArchiveEntry in zipArchive.Entries)
                {
                    using Stream stream = zipArchiveEntry.Open();
                    result.Add(new PackageFile(zipArchiveEntry.FullName, System.Convert.ToHexStringLower(SHA256.HashData(stream)), zipArchiveEntry.Length));
                }

                return result;
            }

            public void Dispose()
            {
                eCDsa.Dispose();
                Modify.TryDeleteDirectory(DirectoryPath, 10);
            }

            /// <summary>Publishes a release. Its index always lists the files of the right package.</summary>
            public void Offer(string version, byte[]? bytes_Package = null, byte[]? bytes_Delta = null, Func<string, string>? func_Feed = null, Func<List<PackageFile>, List<PackageFile>>? func_Files = null, ECDsa? eCDsa = null, string purpose = "digi-node-release")
            {
                List<PackageFile> packageFiles = PackageFiles(Package(version));
                byte[] bytes = bytes_Package ?? Package(version);
                Files[$"DiGi.Node-{version}-stable-full.nupkg"] = bytes;
                List<string> assets = [Asset(version, "Full", bytes)];
                if (bytes_Delta is not null)
                {
                    Files[$"DiGi.Node-{version}-stable-delta.nupkg"] = bytes_Delta;
                    assets.Add(Asset(version, "Delta", bytes_Delta));
                }

                string feed = "{\"Assets\":[" + string.Join(",", assets) + "]}";
                NodeReleaseIndex nodeReleaseIndex = new(version, DateTimeOffset.UtcNow, "10.0.0", func_Feed?.Invoke(feed) ?? feed, func_Files?.Invoke(packageFiles) ?? packageFiles);
                byte[] bytes_Index = Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String(nodeReleaseIndex)!);
                byte[] bytes_Signature = (eCDsa ?? this.eCDsa).SignData(DiGi.Node.Query.PurposeSignatureBytes(purpose, bytes_Index)!, HashAlgorithmName.SHA256);
                Index = Core.Convert.ToSystem_String(new NodeSignedContent(System.Convert.ToBase64String(bytes_Index), new PackageSignature(NodeSignatureAlgorithm.EcdsaP256Sha256, "release", System.Convert.ToBase64String(bytes_Signature))));
            }

            public List<string> PackageNames()
            {
                return [.. Directory.GetFiles(PackagesPath, "*.nupkg").Select(x => Path.GetFileName(x)).Order(StringComparer.Ordinal)];
            }

            /// <summary>Lets the program that applies deltas give this package, whatever it is asked for.</summary>
            public void Rebuild(byte[] bytes)
            {
                File.WriteAllBytes(Path.Combine(DirectoryPath, "rebuilt.bin"), bytes);
                UpdateExePath = Path.Combine(DirectoryPath, "Update.cmd");

                // Velopack calls: patch --old <base> --output <target> ...
                File.WriteAllText(UpdateExePath, "@copy /y /b \"%~dp0rebuilt.bin\" \"%~5\"");
            }

            public NodeUpdater Updater(TimeSpan? stall = null, Func<TimeSpan, CancellationToken, Task>? delayAsync = null, IEnumerable<PackageKey>? packageKeys = null)
            {
                if (UpdateExePath.Length == 0)
                {
                    UpdateExePath = Path.Combine(DirectoryPath, "Update.exe");
                }

                HttpClient httpClient = new(new StubNodeHandler(Answer)) { BaseAddress = new Uri("https://localhost/") };
                TestVelopackLocator testVelopackLocator = new("DiGi.Node", version, PackagesPath, Path.Combine(DirectoryPath, "current"), DirectoryPath, UpdateExePath, "stable");
                return new NodeUpdater(httpClient, packageKeys ?? [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))], testVelopackLocator, stall ?? TimeSpan.FromMilliseconds(200), delayAsync ?? ((_, cancellationToken) => Task.Delay(1, cancellationToken)));
            }

            private HttpResponseMessage Answer(HttpRequestMessage httpRequestMessage, string route)
            {
                Routes.Add(route);
                int offset = (int)(httpRequestMessage.Headers.Range?.Ranges.First().From ?? 0);
                Offsets.Add(offset);
                if (Func?.Invoke(route, offset) is HttpResponseMessage httpResponseMessage)
                {
                    return httpResponseMessage;
                }

                byte[]? bytes = route == DiGi.Node.Constants.ReleaseFileName.Index ? (Index is null ? null : Encoding.UTF8.GetBytes(Index)) : Files.GetValueOrDefault(route);
                if (bytes is null)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                HttpResponseMessage result = new(offset > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new ByteArrayContent(bytes[offset..]) };
                if (offset > 0)
                {
                    result.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length);
                }

                return result;
            }
        }

        /// <summary>
        /// The body of an answer that ends or falls silent after some bytes.
        /// </summary>
        private sealed class SilentStream(byte[] bytes, bool isSilent) : MemoryStream(bytes)
        {
            public override bool CanSeek => false;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int result = await base.ReadAsync(buffer, cancellationToken);
                if (result == 0 && isSilent)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                return result;
            }
        }
    }
}
