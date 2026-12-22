using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // The everyday capability of a plain folder right: no process of the facts runs with it.
        private const string PackageCapabilitySid = "S-1-15-3-1024-1-2-3-4-5-6-7-8";

        private static byte[] PackageZip(byte[] bytes_Manifest, params (string Path, byte[] Bytes)[] files)
        {
            using MemoryStream memoryStream = new();
            using (ZipArchive zipArchive = new(memoryStream, ZipArchiveMode.Create, true))
            {
                foreach ((string path, byte[] bytes) in files.Prepend(("manifest.json", bytes_Manifest)))
                {
                    using Stream stream = zipArchive.CreateEntry(path, CompressionLevel.NoCompression).Open();
                    stream.Write(bytes);
                }
            }

            return memoryStream.ToArray();
        }

        private static string PackageHash(byte[] bytes)
        {
            return System.Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

        private static byte[] RandomBytes(int count, int seed = 1)
        {
            byte[] result = new byte[count];
            new Random(seed).NextBytes(result);
            return result;
        }

        /// <summary>
        /// Gives a number of bytes and then breaks, or waits until it is cancelled.
        /// </summary>
        private sealed class BreakingStream : MemoryStream
        {
            private readonly bool isSilent;

            public BreakingStream(byte[] bytes, bool isSilent)
                : base(bytes)
            {
                this.isSilent = isSilent;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int result = await base.ReadAsync(buffer, cancellationToken);
                if (result == 0)
                {
                    if (isSilent)
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }

                    throw new IOException("The connection broke.");
                }

                return result;
            }
        }

        /// <summary>
        /// The package routes of the server, with the faults a fact asks for.
        /// </summary>
        private sealed class FakePackageServer
        {
            private readonly StubNodeServer stubNodeServer = new();

            /// <summary>Answers in place of the package route when it gives a response.</summary>
            public Func<HttpRequestMessage, HttpResponseMessage?>? Override { get; set; }

            /// <summary>How many bytes each of the next answers gives before the connection breaks.</summary>
            public Queue<int> Cuts { get; } = [];

            public bool IgnoresRange { get; set; }

            public bool IsSilent { get; set; }

            public Dictionary<string, NodeSignedManifestResult> Manifests { get; } = [];

            public Dictionary<string, byte[]> Packages { get; } = [];

            /// <summary>The start of the part every package request asked for.</summary>
            public List<long> Offsets { get; } = [];

            public int ManifestRequests { get; private set; }

            public HttpResponseMessage Answer(HttpRequestMessage httpRequestMessage, string route)
            {
                if (!route.StartsWith("node/packages/", StringComparison.Ordinal))
                {
                    return stubNodeServer.Answer(httpRequestMessage, route);
                }

                lock (Offsets)
                {
                    string sha256 = route.Split('/')[2];
                    if (route.EndsWith("/manifest", StringComparison.Ordinal))
                    {
                        ManifestRequests++;
                        return Manifests.TryGetValue(sha256, out NodeSignedManifestResult? nodeSignedManifestResult) ? JsonAnswer(200, nodeSignedManifestResult) : JsonAnswer(404, new NodeErrorResult("NotFound", "No."));
                    }

                    long offset = httpRequestMessage.Headers.Range?.Ranges.Single().From ?? 0;
                    Offsets.Add(offset);
                    Assert.Equal(offset > 0 ? $"\"{sha256}\"" : null, httpRequestMessage.Headers.IfRange?.EntityTag?.Tag);
                    if (Override?.Invoke(httpRequestMessage) is HttpResponseMessage httpResponseMessage)
                    {
                        return httpResponseMessage;
                    }

                    byte[] bytes = Packages[sha256];
                    if (IgnoresRange)
                    {
                        offset = 0;
                    }

                    return offset >= bytes.Length ? OutOfRange(bytes.Length) : Part(bytes, sha256, offset);
                }
            }

            public static HttpResponseMessage OutOfRange(long length)
            {
                HttpResponseMessage result = new((System.Net.HttpStatusCode)416) { Content = new ByteArrayContent([]) };
                result.Content.Headers.ContentRange = new ContentRangeHeaderValue(length);
                return result;
            }

            public HttpResponseMessage Part(byte[] bytes, string eTag, long offset)
            {
                HttpContent httpContent = Cuts.TryDequeue(out int count)
                    ? new StreamContent(new BreakingStream(bytes[(int)offset..(int)Math.Min(bytes.Length, offset + count)], IsSilent))
                    : new ByteArrayContent(bytes, (int)offset, bytes.Length - (int)offset);
                httpContent.Headers.ContentLength = bytes.Length - offset;
                HttpResponseMessage result = new(offset == 0 ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.PartialContent) { Content = httpContent };
                result.Headers.ETag = new EntityTagHeaderValue($"\"{eTag}\"");
                if (offset > 0)
                {
                    httpContent.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length);
                }

                return result;
            }
        }

        /// <summary>
        /// A package cache in a folder of its own, with a release key of its own and a server that breaks on demand.
        /// </summary>
        private sealed class PackageHarness : IDisposable
        {
            private readonly List<IDisposable> disposables = [];
            private readonly ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            private readonly MemoryNodeKeyStore memoryNodeKeyStore = new();

            public PackageHarness()
            {
                memoryNodeKeyStore.Create("stub.key");
                string path = Path.Combine(DirectoryPath, "identity.json");
                Assert.True(new NodeIdentity(Guid.NewGuid(), "stub.key", NodeKeyKind.Software, null, Clock.UtcNow).Write(path));
            }

            public NodeTestClock Clock { get; } = new();

            /// <summary>The waits between two tries. None of them really waits.</summary>
            public List<TimeSpan> Delays { get; } = [];

            public string DirectoryPath { get; } = NewNodeDirectory();

            public string FilesPath => Path.Combine(DirectoryPath, "files");

            public string PackagesPath => Path.Combine(DirectoryPath, "packages");

            public FakePackageServer Server { get; } = new();

            public NodeSettingOptions Settings { get; } = new() { MinFreeDiskGiB = 0 };

            /// <summary>The cache as a start of the tray makes it.</summary>
            public NodePackageCache Cache(TimeSpan? timeout = null)
            {
                NodeWebAPIClient nodeWebAPIClient = ClientOf(new StubNodeHandler(Server.Answer), timeout);
                NodeSession nodeSession = new(memoryNodeKeyStore, nodeWebAPIClient, Path.Combine(DirectoryPath, "identity.json"), Clock);
                NodePackageCache result = new(DirectoryPath, new NodeJobChannel(nodeSession, nodeWebAPIClient), [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))], () => Settings, Clock, (delay, cancellationToken) =>
                {
                    lock (Delays)
                    {
                        Delays.Add(delay);
                    }

                    return Task.Delay(1, cancellationToken);
                });
                disposables.Add(result);
                disposables.Add(nodeSession);
                return result;
            }

            /// <summary>Signs a package and gives it to the server.</summary>
            public NodePackageReference Offer(PackageManifest packageManifest, params (string Path, byte[] Bytes)[] files)
            {
                byte[] bytes_Manifest = packageManifest.ToSystem_Bytes()!;
                return Offer(bytes_Manifest, PackageZip(bytes_Manifest, files), eCDsa);
            }

            public NodePackageReference Offer(byte[] bytes_Manifest, byte[] bytes_Package, ECDsa eCDsa_Signing)
            {
                string sha256 = PackageHash(bytes_Package);
                PackageSignature packageSignature = new(NodeSignatureAlgorithm.EcdsaP256Sha256, "release", System.Convert.ToBase64String(eCDsa_Signing.SignData(bytes_Manifest, HashAlgorithmName.SHA256)));
                Server.Manifests[sha256] = new NodeSignedManifestResult(System.Convert.ToBase64String(bytes_Manifest), packageSignature);
                Server.Packages[sha256] = bytes_Package;
                return new NodePackageReference(sha256, PackageHash(bytes_Manifest), PackageTrust.System, null);
            }

            public NodePackageReference Offer(params (string Path, byte[] Bytes)[] files)
            {
                return Offer(Manifest(files), files);
            }

            public ECDsa Key => eCDsa;

            public static PackageManifest Manifest(IEnumerable<(string Path, byte[] Bytes)> files, PackageTrust packageTrust = PackageTrust.System, int runtimeApi = 1, PackageKind packageKind = PackageKind.Task, NodeSandboxMode nodeSandboxMode = NodeSandboxMode.Lpac, string? type = "A.B", string name = "digi.test")
            {
                List<PackageFile> packageFiles = [.. files.Select(x => new PackageFile(x.Path, PackageHash(x.Bytes), x.Bytes.Length))];
                return new PackageManifest(
                    name,
                    "1.0.0",
                    packageTrust,
                    packageKind,
                    runtimeApi,
                    "net10.0",
                    ["Microsoft.NETCore.App"],
                    new PackageEntryPoint(Path.GetFileName(packageFiles[0].Path), type),
                    null,
                    nodeSandboxMode,
                    "{}",
                    packageFiles,
                    new PackageExecution(true, true, 5, false),
                    null,
                    new PackageResources(1, 0, 1),
                    new PackageLimits(60, 512, null, packageKind == PackageKind.Step ? 1 : null));
            }

            public void Dispose()
            {
                disposables.ForEach(x => x.Dispose());
                eCDsa.Dispose();
                DiGi.Node.UI.Modify.TryDeleteDirectory(DirectoryPath, 50);
            }
        }
    }
}
