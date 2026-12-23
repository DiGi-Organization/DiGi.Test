using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        private const string ArtifactTypeName = "Facts.Model";

        private const string ArtifactTypeName_Inner = "Facts.Part";

        /// <summary>The content of an artifact of objects, each with one object inside.</summary>
        private static byte[] ArtifactObjects(string typeName = ArtifactTypeName, string typeName_Inner = ArtifactTypeName_Inner, int count = 1)
        {
            string type = Core.Constants.Serialization.PropertyName.Type;
            return Encoding.UTF8.GetBytes(string.Concat("[", string.Join(",", Enumerable.Range(0, count).Select(x => $"{{\"{type}\":\"{typeName},Facts\",\"Number\":{x},\"Part\":{{\"{type}\":\"{typeName_Inner},Facts\"}}}}")), "]"));
        }

        private static byte[] ArtifactFile(byte[] bytes)
        {
            using MemoryStream memoryStream = new();
            using (GZipStream gZipStream = new(memoryStream, CompressionLevel.Fastest, true))
            {
                gZipStream.Write(bytes);
            }

            return memoryStream.ToArray();
        }

        /// <summary>Makes a folder that leads to another one.</summary>
        private static async Task JunctionAsync(string path, string path_Target)
        {
            using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{path_Target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }

        /// <summary>
        /// The artifact route of the server in memory, and a data folder of its own.
        /// </summary>
        private sealed class ArtifactHarness : IDisposable
        {
            private readonly List<NodeArtifactCache> nodeArtifactCaches = [];

            public string ArtifactsPath => Path.Combine(DirectoryPath, "artifacts");

            public NodeTestClock Clock { get; } = new();

            /// <summary>How many bytes each of the next answers gives before the connection breaks.</summary>
            public Queue<int> Cuts { get; } = [];

            public List<TimeSpan> Delays { get; } = [];

            public string DirectoryPath { get; } = NewNodeDirectory();

            /// <summary>The stored files by the id of the artifact.</summary>
            public Dictionary<string, byte[]> Files { get; } = [];

            /// <summary>The start of the part every request asked for that had the right token.</summary>
            public List<long> Offsets { get; } = [];

            /// <summary>Called for every request, before anything else.</summary>
            public Action<int>? Requesting { get; set; }

            public int Requests { get; private set; }

            public NodeSettingOptions Settings { get; } = new() { MinFreeDiskGiB = 0 };

            public string Token { get; set; } = "token";

            public NodeArtifactCache Cache()
            {
                NodeArtifactCache result = new(DirectoryPath, ClientOf(new StubNodeHandler(Answer)), () => Settings, Clock, (delay, cancellationToken) =>
                {
                    lock (Delays)
                    {
                        Delays.Add(delay);
                    }

                    return Task.Delay(1, cancellationToken);
                });
                nodeArtifactCaches.Add(result);
                return result;
            }

            public string Offer(byte[] bytes, NodeArtifactKind nodeArtifactKind)
            {
                byte[] bytes_Prefix = Encoding.ASCII.GetBytes(nodeArtifactKind == NodeArtifactKind.Object ? "digi-object\n" : "digi-file\n");
                string result = PackageHash([.. bytes_Prefix, .. bytes]);
                Files[result] = ArtifactFile(bytes);
                return result;
            }

            public string StoredPath(string sha256, string extension = ".gz")
            {
                return Path.Combine(ArtifactsPath, sha256 + extension);
            }

            public void Dispose()
            {
                nodeArtifactCaches.ForEach(x => x.Dispose());
                DiGi.Node.UI.Modify.TryDeleteDirectory(DirectoryPath, 50);
            }

            private HttpResponseMessage Answer(HttpRequestMessage httpRequestMessage, string route)
            {
                lock (Offsets)
                {
                    Requests++;
                    Requesting?.Invoke(Requests);
                    if (httpRequestMessage.Headers.Authorization?.Parameter != Token)
                    {
                        return JsonAnswer(401, new NodeErrorResult(null, "No."));
                    }

                    if (!Files.TryGetValue(route.Split('/')[^1], out byte[]? bytes))
                    {
                        return JsonAnswer(404, new NodeErrorResult("NotFound", "No."));
                    }

                    // The tag is the hash of the stored file, which is not the id.
                    string eTag = $"\"{PackageHash(bytes)}\"";
                    int offset = (int)(httpRequestMessage.Headers.Range?.Ranges.Single().From ?? 0);
                    Offsets.Add(offset);
                    if (offset > 0 && httpRequestMessage.Headers.IfRange?.EntityTag?.Tag != eTag)
                    {
                        offset = 0;
                    }

                    return Artifact(bytes, offset, eTag, Cuts.TryDequeue(out int count) ? count : null);
                }
            }
        }
    }
}
