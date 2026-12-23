using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that each artifact call sends the right method to the right route with the token it is given, and reads the answer.
        /// </summary>
        [Fact]
        public async Task NodeArtifactTransfer_Routes()
        {
            Guid jobId = Guid.NewGuid();
            Guid uploadId = Guid.NewGuid();
            string sha256 = PackageHash([1]);
            byte[] bytes = RandomBytes(200_000);
            byte[] bytes_Received = [];
            List<string> requests = [];
            NodeWebAPIClient nodeWebAPIClient = ClientOf(new StubNodeHandler(async (httpRequestMessage, route, cancellationToken) =>
            {
                requests.Add($"{httpRequestMessage.Method} {route} {httpRequestMessage.Headers.Authorization}");
                if (httpRequestMessage.Method == HttpMethod.Put)
                {
                    bytes_Received = await httpRequestMessage.Content!.ReadAsByteArrayAsync(cancellationToken);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                return route.Split('/')[^1] switch
                {
                    "deliver" => JsonAnswer(200, new NodeJobDeliveryResult("delivery", 900)),
                    "uploads" => JsonAnswer(200, new NodeArtifactUploadResult(uploadId)),
                    "commit" => JsonAnswer(200, new NodeArtifactResult(sha256, NodeArtifactKind.File, null, null, 10, 20)),
                    _ => Artifact(bytes, 0, "\"stored\"")
                };
            }));

            NodeWebAPIResult<NodeJobDeliveryResult> nodeWebAPIResult_Delivery = await nodeWebAPIClient.DeliverJobAsync(jobId, new NodeJobRequest(Guid.NewGuid()), "session");
            Assert.Equal(("delivery", 900), (nodeWebAPIResult_Delivery.Value?.DeliveryToken, nodeWebAPIResult_Delivery.Value?.ExpiresIn));

            Assert.Equal(uploadId, (await nodeWebAPIClient.StartArtifactUploadAsync(jobId, new NodeArtifactUploadRequest(NodeArtifactKind.File, sha256, "text/plain", "a.txt", "out"), "delivery")).Value?.UploadId);

            using MemoryStream memoryStream_Part = new(bytes);
            memoryStream_Part.Position = 5;
            NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await nodeWebAPIClient.UploadArtifactPartAsync(jobId, uploadId, 7, memoryStream_Part, "delivery");
            Assert.True(nodeWebAPIResult.IsSuccess);
            Assert.Equal(bytes.Length, nodeWebAPIResult.Value!.Length);
            Assert.Equal(bytes, bytes_Received);
            Assert.True(memoryStream_Part.CanRead);

            Assert.Equal(sha256, (await nodeWebAPIClient.CommitArtifactUploadAsync(jobId, uploadId, "delivery")).Value?.Sha256);

            using MemoryStream memoryStream = new();
            Assert.Equal(bytes.Length, (await nodeWebAPIClient.DownloadArtifactAsync(jobId, sha256, memoryStream, null, null, "job")).Value?.Length);
            Assert.Equal(bytes, memoryStream.ToArray());

            Assert.Equal(
            [
                $"POST node/jobs/{jobId:D}/deliver Bearer session",
                $"POST node/jobs/{jobId:D}/artifacts/uploads Bearer delivery",
                $"PUT node/jobs/{jobId:D}/artifacts/uploads/{uploadId:D}/parts/7 Bearer delivery",
                $"POST node/jobs/{jobId:D}/artifacts/uploads/{uploadId:D}/commit Bearer delivery",
                $"GET node/jobs/{jobId:D}/artifacts/{sha256} Bearer job"
            ], requests);
        }

        /// <summary>
        /// Verifies that a broken download goes on where it stopped with the tag of the stored file, which is not the id of the artifact, and that the tag is there before the first byte is.
        /// </summary>
        [Fact]
        public async Task NodeArtifactTransfer_DownloadResumes()
        {
            byte[] bytes = RandomBytes(5000);
            using MemoryStream memoryStream = new();
            List<string?> eTags = [];
            List<long> lengths = [];
            List<string> requests = [];
            NodeWebAPIClient nodeWebAPIClient = ClientOf(new StubNodeHandler((httpRequestMessage, route) =>
            {
                requests.Add($"{httpRequestMessage.Headers.Range} {httpRequestMessage.Headers.IfRange}");
                return httpRequestMessage.Headers.Range is null ? Artifact(bytes, 0, "\"stored\"", 1000) : Artifact(bytes, 1000, "\"stored\"");
            }));

            Assert.True((await nodeWebAPIClient.DownloadArtifactAsync(Guid.NewGuid(), "id", memoryStream, null, keep, "job")).IsNetworkFailure);
            Assert.Equal(bytes[..1000], memoryStream.ToArray());

            NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await nodeWebAPIClient.DownloadArtifactAsync(Guid.NewGuid(), "id", memoryStream, eTags[0], keep, "job");
            Assert.Equal((200, 5000L), (nodeWebAPIResult.StatusCode, nodeWebAPIResult.Value?.Length));
            Assert.Equal(bytes, memoryStream.ToArray());
            Assert.Equal([" ", "bytes=1000- \"stored\""], requests);
            Assert.Equal(["\"stored\""], eTags);
            Assert.Equal([0L], lengths);

            void keep(string? eTag)
            {
                eTags.Add(eTag);
                lengths.Add(memoryStream.Length);
            }
        }

        /// <summary>
        /// Verifies that a download begins again when nothing proves that the rest belongs to the same file, and never joins two files.
        /// </summary>
        [Fact]
        public async Task NodeArtifactTransfer_DownloadStartsAgain()
        {
            byte[] bytes = RandomBytes(5000);

            // Without a tag, or with one that is none, no part is asked for.
            foreach (string? eTag in new[] { null, "", "stored" })
            {
                await runAsync(eTag, false, Artifact(bytes, 0, "\"new\""), true, ["\"new\""]);
            }

            // Another file behind the same id, and one whose tag promises too little to go on with.
            await runAsync("\"stored\"", true, Artifact(bytes, 0, "\"new\""), true, ["\"new\""]);
            await runAsync("\"stored\"", true, Artifact(bytes, 0, "W/\"new\""), true, [null]);

            // Parts that do not fit.
            await runAsync("\"stored\"", true, Artifact(bytes, 1000, "\"new\""), false, []);
            await runAsync("\"stored\"", true, Artifact(bytes, 2000, "\"stored\""), false, []);
            await runAsync("\"stored\"", true, FakePackageServer.OutOfRange(500), false, []);

            async Task runAsync(string? eTag, bool isPartAsked, HttpResponseMessage httpResponseMessage, bool isSuccess, string?[] eTags_Expected)
            {
                using MemoryStream memoryStream = new();
                memoryStream.Write(RandomBytes(1000, 2));
                List<string?> eTags = [];
                bool? isAsked = null;
                NodeWebAPIClient nodeWebAPIClient = ClientOf(new StubNodeHandler((httpRequestMessage, route) =>
                {
                    isAsked = httpRequestMessage.Headers.Range is not null;
                    return httpResponseMessage;
                }));

                NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await nodeWebAPIClient.DownloadArtifactAsync(Guid.NewGuid(), "id", memoryStream, eTag, eTags.Add, "job");

                Assert.Equal(isPartAsked, isAsked);
                Assert.Equal(isSuccess, nodeWebAPIResult.IsSuccess);
                Assert.Equal(!isSuccess, nodeWebAPIResult.IsNetworkFailure);
                Assert.Equal(isSuccess ? bytes : [], memoryStream.ToArray());
                Assert.Equal(eTags_Expected, eTags);
            }
        }

        /// <summary>
        /// Verifies that a download that is there in full is a success, that one over the limit is refused before its first byte, and that a file the server lost is told apart.
        /// </summary>
        [Fact]
        public async Task NodeArtifactTransfer_DownloadEnds()
        {
            byte[] bytes = RandomBytes(1000);
            using MemoryStream memoryStream = new();
            memoryStream.Write(bytes);
            NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await runAsync(() => FakePackageServer.OutOfRange(1000));
            Assert.Equal((200, 1000L), (nodeWebAPIResult.StatusCode, nodeWebAPIResult.Value?.Length));
            Assert.Equal(bytes, memoryStream.ToArray());

            // What arrived so far stays when the server only refuses.
            nodeWebAPIResult = await runAsync(() => JsonAnswer(410, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.FileMissing, "Gone.")));
            Assert.Equal((410, DiGi.Node.Constants.NodeErrorCode.FileMissing), (nodeWebAPIResult.StatusCode, nodeWebAPIResult.Code));
            Assert.Equal(1000, memoryStream.Length);

            // Exactly the limit is taken: the announced bytes are missing then, which is another error.
            foreach ((int extra, int statusCode) in new[] { (0, 0), (1, 413) })
            {
                nodeWebAPIResult = await runAsync(() =>
                {
                    HttpResponseMessage result = Artifact([], 0, "\"stored\"");
                    result.Content.Headers.ContentLength = DiGi.Node.Constants.Limit.ArtifactStoredBytes + extra;
                    return result;
                });
                Assert.Equal(statusCode, nodeWebAPIResult.StatusCode);
                Assert.Equal(0, memoryStream.Length);
            }

            Task<NodeWebAPIResult<NodeTransfer>> runAsync(Func<HttpResponseMessage> func)
            {
                return ClientOf(new StubNodeHandler((httpRequestMessage, route) => func())).DownloadArtifactAsync(Guid.NewGuid(), "id", memoryStream, "\"stored\"", null, "job");
            }
        }

        /// <summary>
        /// Verifies that refusals of a part are read, that a lost connection and a silent server are answers of status 0, and that an error of the file itself is thrown, because no repetition would help.
        /// </summary>
        [Fact]
        public async Task NodeArtifactTransfer_PartFailures()
        {
            using MemoryStream memoryStream = new(RandomBytes(1000));
            NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await runAsync(memoryStream, (_, _) => Task.FromResult(JsonAnswer(409, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.QuotaExceeded, "Full."))));
            Assert.Equal((409, DiGi.Node.Constants.NodeErrorCode.QuotaExceeded), (nodeWebAPIResult.StatusCode, nodeWebAPIResult.Code));

            nodeWebAPIResult = await runAsync(memoryStream, (_, _) => Task.FromResult(JsonAnswer(503, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.StorageFull, "Full."), TimeSpan.FromSeconds(30))));
            Assert.Equal((503, DiGi.Node.Constants.NodeErrorCode.StorageFull, TimeSpan.FromSeconds(30)), (nodeWebAPIResult.StatusCode, nodeWebAPIResult.Code, nodeWebAPIResult.RetryAfter));

            // The page of a captive portal is no kept part.
            Assert.False((await runAsync(memoryStream, (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Sign in</html>") }))).IsSuccess);

            Assert.True((await runAsync(memoryStream, (_, _) => throw new HttpRequestException("Lost."))).IsNetworkFailure);
            Assert.True((await runAsync(memoryStream, waitAsync)).IsNetworkFailure);
            Assert.True(memoryStream.CanRead);

            using BrokenPartStream brokenPartStream = new();
            Assert.Equal("The disk broke.", (await Assert.ThrowsAsync<IOException>(() => runAsync(brokenPartStream, sendAsync))).Message);

            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runAsync(memoryStream, sendAsync, cancellationTokenSource.Token));

            static async Task<HttpResponseMessage> sendAsync(HttpRequestMessage httpRequestMessage, CancellationToken cancellationToken)
            {
                await httpRequestMessage.Content!.CopyToAsync(Stream.Null, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            static async Task<HttpResponseMessage> waitAsync(HttpRequestMessage httpRequestMessage, CancellationToken cancellationToken)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            static Task<NodeWebAPIResult<NodeTransfer>> runAsync(Stream stream, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> func, CancellationToken cancellationToken = default)
            {
                return ClientOf(new StubNodeHandler((httpRequestMessage, route, cancellationToken_Request) => func(httpRequestMessage, cancellationToken_Request)), TimeSpan.FromMilliseconds(200)).UploadArtifactPartAsync(Guid.NewGuid(), Guid.NewGuid(), 1, stream, "delivery", cancellationToken);
            }
        }

        // An answer of the artifact route: the file from an offset on, cut after count bytes when one is given.
        private static HttpResponseMessage Artifact(byte[] bytes, int offset, string eTag, int? count = null)
        {
            HttpContent httpContent = count is int count_Cut ? new StreamContent(new BreakingStream(bytes[offset..(offset + count_Cut)], false)) : new ByteArrayContent(bytes, offset, bytes.Length - offset);
            httpContent.Headers.ContentLength = bytes.Length - offset;
            if (offset > 0)
            {
                httpContent.Headers.ContentRange = new ContentRangeHeaderValue(offset, bytes.Length - 1, bytes.Length);
            }

            HttpResponseMessage result = new(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = httpContent };
            result.Headers.ETag = EntityTagHeaderValue.Parse(eTag);
            return result;
        }

        private sealed class BrokenPartStream : MemoryStream
        {
            public BrokenPartStream()
                : base(new byte[1000])
            {
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                throw new IOException("The disk broke.");
            }
        }
    }
}
