using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using DiGi.Node.WebAPI.Classes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        private static readonly string artifactsDirectory = Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, "artifacts");

        private static byte[] Gzip(byte[] bytes)
        {
            using MemoryStream memoryStream = new();
            using (GZipStream gZipStream = new(memoryStream, CompressionLevel.Fastest, leaveOpen: true))
            {
                gZipStream.Write(bytes);
            }

            return memoryStream.ToArray();
        }

        private static byte[] Unzip(byte[] bytes)
        {
            using GZipStream gZipStream = new(new MemoryStream(bytes), CompressionMode.Decompress);
            using MemoryStream memoryStream = new();
            gZipStream.CopyTo(memoryStream);
            return memoryStream.ToArray();
        }

        private static string ArtifactId(NodeArtifactKind nodeArtifactKind, byte[] content)
        {
            return DiGi.Node.Query.NodeArtifactContentResult(new MemoryStream(content), nodeArtifactKind, nodeArtifactKind == NodeArtifactKind.File ? null : ["A.B"], nodeArtifactKind == NodeArtifactKind.File ? null : ["A.C"]).Sha256!;
        }

        // Starts an upload of a CSV file and gives its id.
        private static async Task<Guid> StartFileAsync(NodeWebAPIHost nodeWebAPIHost, string route, string token, string sha256, string? fileName = "a.csv", string? outputName = null)
        {
            using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads", token, new NodeArtifactUploadRequest(NodeArtifactKind.File, sha256, "text/csv", fileName, outputName));
            return (await ReadAsync<NodeArtifactUploadResult>(httpResponseMessage)).UploadId;
        }

        private static async Task<HttpResponseMessage> PutPartAsync(NodeWebAPIHost nodeWebAPIHost, string route, string token, Guid uploadId, string number, byte[] bytes)
        {
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Put, $"{route}/uploads/{uploadId}/parts/{number}") { Content = new ByteArrayContent(bytes) };
            httpRequestMessage.Headers.Authorization = new("Bearer", token);
            return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
        }

        private static async Task<HttpResponseMessage> CommitAsync(NodeWebAPIHost nodeWebAPIHost, string route, string token, Guid uploadId)
        {
            return await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads/{uploadId}/commit", token);
        }

        private static async Task AssertRefusedAsync(HttpStatusCode httpStatusCode, string code, Task<HttpResponseMessage> task)
        {
            using HttpResponseMessage httpResponseMessage = await task;
            string text = await httpResponseMessage.Content.ReadAsStringAsync();
            Assert.True(httpResponseMessage.StatusCode == httpStatusCode && text.Contains($"\"{code}\"", StringComparison.Ordinal), $"{(int)httpResponseMessage.StatusCode} instead of {(int)httpStatusCode} {code}: {text}");
        }

        private static async Task AssertDoneAsync(Task<HttpResponseMessage> task)
        {
            using HttpResponseMessage httpResponseMessage = await task;
            Assert.True(httpResponseMessage.IsSuccessStatusCode, $"{(int)httpResponseMessage.StatusCode}: {await httpResponseMessage.Content.ReadAsStringAsync()}");
        }

        // The host, an empty database and an empty folder of artifacts.
        private static async Task<(NodeWebAPIHost NodeWebAPIHost, NpgsqlConnection NpgsqlConnection)> ArtifactHostAsync()
        {
            NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");
            if (Directory.Exists(artifactsDirectory))
            {
                Directory.Delete(artifactsDirectory, true);
            }

            return (nodeWebAPIHost, await OpenNodeWebAPIDatabaseAsync());
        }

        /// <summary>
        /// Proves the way of a file through the user routes (18 §4.2): parts in any order and one of them twice, a commit that may be repeated, the download whole, in part and unchanged, and that another account gets the same 404 for it as for a file nobody has.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserArtifactsController_UploadAndDownload()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            const string route = "node/user/artifacts";
            string token = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            string token_Other = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());

            byte[] content = Encoding.UTF8.GetBytes(string.Join("\n", Enumerable.Range(0, 5000)));
            string sha256 = ArtifactId(NodeArtifactKind.File, content);
            byte[][] parts = [Gzip(content[..7000]), Gzip(content[7000..9000]), Gzip(content[9000..])];

            Guid uploadId = await StartFileAsync(nodeWebAPIHost, route, token, sha256);
            await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadId, "3", parts[2]));
            await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadId, "1", Gzip([1, 2, 3])));
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, CommitAsync(nodeWebAPIHost, route, token, uploadId));
            await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadId, "1", parts[0]));
            await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadId, "2", parts[1]));

            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, PutPartAsync(nodeWebAPIHost, route, token_Other, uploadId, "1", parts[0]));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, CommitAsync(nodeWebAPIHost, route, token_Other, uploadId));

            for (int i = 0; i < 2; i++)
            {
                using HttpResponseMessage httpResponseMessage_Commit = await CommitAsync(nodeWebAPIHost, route, token, uploadId);
                NodeArtifactResult nodeArtifactResult = await ReadAsync<NodeArtifactResult>(httpResponseMessage_Commit);
                Assert.Equal((sha256, NodeArtifactKind.File, (long)content.Length, (long)parts.Sum(x => x.Length)), (nodeArtifactResult.Sha256, nodeArtifactResult.Kind, nodeArtifactResult.ContentBytes, nodeArtifactResult.StoredBytes));
            }

            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, PutPartAsync(nodeWebAPIHost, route, token, uploadId, "1", parts[0]));
            Assert.Empty(Directory.GetDirectories(Path.Combine(artifactsDirectory, "uploads")));

            byte[] stored = [.. parts.SelectMany(x => x)];
            string eTag;
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}/{sha256}", token))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                byte[] bytes = await httpResponseMessage.Content.ReadAsByteArrayAsync();
                Assert.Equal(stored, bytes);
                Assert.Equal(content, Unzip(bytes));
                Assert.Equal("application/gzip", httpResponseMessage.Content.Headers.ContentType?.MediaType);
                Assert.Equal(("attachment", "a.csv.gz"), (httpResponseMessage.Content.Headers.ContentDisposition?.DispositionType, httpResponseMessage.Content.Headers.ContentDisposition?.FileName));
                eTag = httpResponseMessage.Headers.ETag!.Tag;
                Assert.Equal($"\"{System.Convert.ToHexStringLower(SHA256.HashData(stored))}\"", eTag);
            }

            using (HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, $"{route}/{sha256}"))
            {
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
                httpRequestMessage.Headers.Range = new RangeHeaderValue(100, null);
                httpRequestMessage.Headers.IfRange = new RangeConditionHeaderValue(eTag);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.PartialContent, httpResponseMessage.StatusCode);
                Assert.Equal(stored[100..], await httpResponseMessage.Content.ReadAsByteArrayAsync());
            }

            using (HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, $"{route}/{sha256}"))
            {
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
                httpRequestMessage.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(eTag));
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.NotModified, httpResponseMessage.StatusCode);
            }

            // Neither the download nor the pin tells another account that the file exists.
            List<string> texts = [];
            foreach (string sha256_Temp in new[] { sha256, new string('0', 64), "..%2F..%2FNode.json", sha256.ToUpperInvariant() })
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}/{sha256_Temp}", token_Other);
                Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
                texts.Add(await httpResponseMessage.Content.ReadAsStringAsync());
            }

            Assert.Single(texts.Distinct());
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/{sha256}/pin", token_Other, new NodeArtifactPinRequest(true)));

            await AssertDoneAsync(SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/{sha256}/pin", token, new NodeArtifactPinRequest(true)));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact_ref WHERE pinned AND role = 1 AND expires_at > now() + interval '89 days'"));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/{sha256}/pin", token));

            // A file that is gone from the disk says so, and an upload of the same content by anybody brings it back.
            File.Delete(Path.Combine(artifactsDirectory, sha256[..2], sha256 + ".gz"));
            await AssertRefusedAsync(HttpStatusCode.Gone, NodeErrorCode.FileMissing, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}/{sha256}", token));
            Guid uploadId_Other = await StartFileAsync(nodeWebAPIHost, route, token_Other, sha256, "b.csv");
            await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token_Other, uploadId_Other, "1", Gzip(content)));
            await AssertDoneAsync(CommitAsync(nodeWebAPIHost, route, token_Other, uploadId_Other));
            using HttpResponseMessage httpResponseMessage_Again = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}/{sha256}", token);
            Assert.Equal(content, Unzip(await httpResponseMessage_Again.Content.ReadAsByteArrayAsync()));
        }

        /// <summary>
        /// Proves what a user cannot upload: a request, a part or a content that breaks a rule, each with its own answer, and that a content refused at the commit takes its upload with it.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserArtifactsController_Refusals()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            const string route = "node/user/artifacts";
            string token = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            string sha256 = new('a', 64);

            foreach (NodeArtifactUploadRequest nodeArtifactUploadRequest in new NodeArtifactUploadRequest[]
            {
                new(NodeArtifactKind.Undefined, sha256, null, null, null),
                new(NodeArtifactKind.File, sha256.ToUpperInvariant(), "text/csv", null, null),
                new(NodeArtifactKind.File, "../" + sha256[3..], "text/csv", null, null),
                new(NodeArtifactKind.File, sha256, null, null, null),
                new(NodeArtifactKind.File, sha256, "text/html", null, null),
                new(NodeArtifactKind.File, sha256, "application/x-msdownload", null, null),
                new(NodeArtifactKind.Object, sha256, "text/csv", null, null),
                new(NodeArtifactKind.File, sha256, "text/csv", null, "result"),
                new(NodeArtifactKind.File, sha256, "text/csv", "..\\a.csv", null),
                new(NodeArtifactKind.File, sha256, "text/csv", "a/b.csv", null),
                new(NodeArtifactKind.File, sha256, "text/csv", "a\r\nX: 1.csv", null),
                new(NodeArtifactKind.File, sha256, "text/csv", "CON", null),
            })
            {
                await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads", token, nodeArtifactUploadRequest));
            }

            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact_upload"));

            Guid uploadId = await StartFileAsync(nodeWebAPIHost, route, token, sha256);
            byte[] part = Gzip(Encoding.UTF8.GetBytes(string.Join(",", Enumerable.Range(0, 1000))));
            foreach (string number in new[] { "0", "1001", "-1", "+1", "a", "1.0" })
            {
                await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, PutPartAsync(nodeWebAPIHost, route, token, uploadId, number, part));
            }

            // Not one complete gzip stream: plain, empty, cut, without its trailer, and followed by something else.
            foreach (byte[] bytes in new byte[][] { Encoding.UTF8.GetBytes("a,b,c"), [], part[..(part.Length / 2)], part[..^8], [.. part, 1, 2, 3] })
            {
                await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, PutPartAsync(nodeWebAPIHost, route, token, uploadId, "1", bytes));
            }

            Assert.Empty(Directory.GetFiles(artifactsDirectory, "*", SearchOption.AllDirectories));
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, CommitAsync(nodeWebAPIHost, route, token, uploadId));

            // Another content than the promised one.
            await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadId, "1", part));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, CommitAsync(nodeWebAPIHost, route, token, uploadId));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, CommitAsync(nodeWebAPIHost, route, token, uploadId));

            // Objects of a type nobody listed, and one hidden inside a listed one.
            foreach (string json in new[] { """[{"_type":"System.Evil,A"}]""", """[{"_type":"DiGi.Analytical.Building.Classes.BuildingModel,DiGi.Analytical.Building","X":{"_type":"System.Evil,A"}}]""" })
            {
                byte[] content = Encoding.UTF8.GetBytes(json);
                string sha256_Object = System.Convert.ToHexStringLower(SHA256.HashData([.. "digi-object\n"u8, .. content]));
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads", token, new NodeArtifactUploadRequest(NodeArtifactKind.Object, sha256_Object, null, null, null));
                Guid uploadId_Object = (await ReadAsync<NodeArtifactUploadResult>(httpResponseMessage)).UploadId;
                await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadId_Object, "1", Gzip(content)));
                await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, CommitAsync(nodeWebAPIHost, route, token, uploadId_Object));
            }

            Assert.Equal("0,0", await ScalarAsync(npgsqlConnection, "SELECT concat_ws(',', (SELECT count(*) FROM node.artifact), (SELECT count(*) FROM node.artifact_upload))"));
            Assert.Empty(Directory.GetFiles(artifactsDirectory, "*", SearchOption.AllDirectories));
        }

        /// <summary>
        /// Proves what a job may do with its token (18 §4.2): read its inputs only, upload the outputs its package declares and no more than it says, finish with the delivery token, and nothing at another job.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobArtifactsController_Outputs()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token_User = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "ArtifactFact", "1.0.0", null, null, null, null);
            System.Text.Json.Nodes.JsonObject jsonObject = new()
            {
                ["Kind"] = (int)PackageKind.Step,
                ["TypeNames"] = new System.Text.Json.Nodes.JsonArray("A.B", "A.C"),
                ["Limits"] = new PackageLimits(null, 256, null, 1).ToJsonObject(),
                ["Outputs"] = new System.Text.Json.Nodes.JsonArray(new PackagePort("table", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"]).ToJsonObject(), new PackagePort("model", NodeArtifactKind.Object, PackagePortCount.One, ["A.B"], null).ToJsonObject()),
            };
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET manifest = manifest || '{jsonObject.ToJsonString()}'::jsonb WHERE id = '{packageId}'");
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            string token = nodeJobClaimResult.JobToken!;
            string route = $"node/jobs/{jobId}/artifacts";

            byte[] content = Encoding.UTF8.GetBytes("a;b\n1;2\n");
            string sha256 = ArtifactId(NodeArtifactKind.File, content);

            // The wrong caller: a session of the user or the machine, no token, the token of this job at another one.
            foreach ((string route_Temp, string? token_Temp) in new (string, string?)[] { (route, token_User), (route, sessionToken), (route, null), (route, TokenPrefix.Job + "a"), ($"node/jobs/{Guid.NewGuid()}/artifacts", token) })
            {
                await AssertRefusedAsync(HttpStatusCode.Unauthorized, NodeErrorCode.InvalidSignature, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route_Temp}/uploads", token_Temp, new NodeArtifactUploadRequest(NodeArtifactKind.File, sha256, "text/csv", null, "table")));
                await AssertRefusedAsync(HttpStatusCode.Unauthorized, NodeErrorCode.InvalidSignature, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route_Temp}/{sha256}", token_Temp));
            }

            foreach (NodeArtifactUploadRequest nodeArtifactUploadRequest in new NodeArtifactUploadRequest[]
            {
                new(NodeArtifactKind.File, sha256, "text/csv", null, null),
                new(NodeArtifactKind.File, sha256, "text/csv", null, "other"),
                new(NodeArtifactKind.File, sha256, "text/plain", null, "table"),
                new(NodeArtifactKind.Object, sha256, null, null, "table"),
            })
            {
                await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads", token, nodeArtifactUploadRequest));
            }

            // More than the 1 MiB the package says; random bytes do not get smaller.
            Guid uploadId = await StartFileAsync(nodeWebAPIHost, route, token, sha256, null, "table");
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.OutputLimitExceeded, PutPartAsync(nodeWebAPIHost, route, token, uploadId, "1", Gzip(RandomNumberGenerator.GetBytes(1100000))));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, PutPartAsync(nodeWebAPIHost, "node/user/artifacts", token_User, uploadId, "1", Gzip(content)));
            await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadId, "1", Gzip(content)));

            // The delivery token finishes the upload; the job token still works beside it.
            using HttpResponseMessage httpResponseMessage_Deliver = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/deliver", sessionToken, new NodeJobRequest(nodeJobClaimResult.ClaimId));
            string token_Delivery = (await ReadAsync<NodeJobDeliveryResult>(httpResponseMessage_Deliver)).DeliveryToken!;
            await AssertDoneAsync(CommitAsync(nodeWebAPIHost, route, token_Delivery, uploadId));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.artifact_upload WHERE id = '{uploadId}' AND output_name = 'table' AND committed_at IS NOT NULL"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.artifact_ref WHERE owner_user_id = {nodeUser.UserId} AND role = {(int)NodeArtifactRole.Output}"));

            // The elements have the type of the output; the types inside come from the list of the package.
            foreach ((string json, bool isAccepted) in new[] { ("""[{"_type":"A.B,A","X":{"_type":"A.C,A"}}]""", true), ("""[{"_type":"A.C,A"}]""", false), ("""[{"_type":"A.B,A","X":{"_type":"A.D,A"}}]""", false) })
            {
                byte[] content_Object = Encoding.UTF8.GetBytes(json);
                string sha256_Object = System.Convert.ToHexStringLower(SHA256.HashData([.. "digi-object\n"u8, .. content_Object]));
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads", token, new NodeArtifactUploadRequest(NodeArtifactKind.Object, sha256_Object, null, null, "model"));
                Guid uploadId_Object = (await ReadAsync<NodeArtifactUploadResult>(httpResponseMessage)).UploadId;
                await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadId_Object, "1", Gzip(content_Object)));
                Task<HttpResponseMessage> task = CommitAsync(nodeWebAPIHost, route, token, uploadId_Object);
                await (isAccepted ? AssertDoneAsync(task) : AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, task));
            }

            // A file of the account is not yet an input of the job.
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}/{sha256}", token));
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET input_artifacts = ARRAY['{sha256}'] WHERE id = '{jobId}'");
            using HttpResponseMessage httpResponseMessage_Input = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}/{sha256}", token);
            Assert.Equal(content, Unzip(await httpResponseMessage_Input.Content.ReadAsByteArrayAsync()));
            await AssertRefusedAsync(HttpStatusCode.Unauthorized, NodeErrorCode.InvalidSignature, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}/{sha256}", token_Delivery));

            // Too little room for users is still enough for the outputs of a job; half of it is not.
            TestNodeArtifactDisk testNodeArtifactDisk = (TestNodeArtifactDisk)nodeWebAPIHost.Services.GetRequiredService<NodeArtifactDisk>();
            NodeArtifactUploadRequest nodeArtifactUploadRequest_Table = new(NodeArtifactKind.File, sha256, "text/csv", null, "table");
            testNodeArtifactDisk.FreeGigabytes = 49;
            await AssertDoneAsync(SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads", token, nodeArtifactUploadRequest_Table));
            await AssertRefusedAsync(HttpStatusCode.ServiceUnavailable, NodeErrorCode.StorageFull, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/artifacts/uploads", token_User, new NodeArtifactUploadRequest(NodeArtifactKind.File, sha256, "text/csv", null, null)));
            testNodeArtifactDisk.FreeGigabytes = 24;
            await AssertRefusedAsync(HttpStatusCode.ServiceUnavailable, NodeErrorCode.StorageFull, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads", token, nodeArtifactUploadRequest_Table));
            testNodeArtifactDisk.FreeGigabytes = null;
            await AssertRefusedAsync(HttpStatusCode.ServiceUnavailable, NodeErrorCode.ArtifactsUnavailable, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/uploads", token, nodeArtifactUploadRequest_Table));
        }

        /// <summary>
        /// Proves the limits of the whole storage and of one account against rows that say they are large, and that the user is told which of the two it is.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserArtifactsController_StorageLimits()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string sha256 = new('a', 64);
            NodeArtifactUploadRequest nodeArtifactUploadRequest = new(NodeArtifactKind.File, sha256, "text/csv", null, null);

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.artifact (sha256, kind, stored_sha256, stored_bytes, content_bytes) VALUES ('{sha256}', 2, '{sha256}', {20 * Limit.GigabyteBytes}, 1); INSERT INTO node.artifact_ref (owner_user_id, sha256, role) VALUES ({nodeUser.UserId}, '{sha256}', 1)");
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.QuotaExceeded, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/artifacts/uploads", token, nodeArtifactUploadRequest));
            await AssertDoneAsync(SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/artifacts/uploads", SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser()), nodeArtifactUploadRequest));

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact SET stored_bytes = {(100 * Limit.GigabyteBytes) + 1}");
            await AssertRefusedAsync(HttpStatusCode.ServiceUnavailable, NodeErrorCode.StorageFull, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/artifacts/uploads", token, nodeArtifactUploadRequest));
        }

        /// <summary>
        /// Proves that a pass of the timer deletes the folder of an upload that has no row any more, and no other folder.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSweepService_ArtifactUploads()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            const string route = "node/user/artifacts";
            string token = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            byte[] content = Encoding.UTF8.GetBytes("a");
            List<Guid> uploadIds = [];
            for (int i = 0; i < 3; i++)
            {
                uploadIds.Add(await StartFileAsync(nodeWebAPIHost, route, token, ArtifactId(NodeArtifactKind.File, content)));
                await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadIds[i], "1", Gzip(content)));
            }

            string directory_Uploads = Path.Combine(artifactsDirectory, "uploads");
            Directory.CreateDirectory(Path.Combine(directory_Uploads, "keep"));
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact_upload SET updated_at = now() - interval '25 hours' WHERE id = '{uploadIds[0]}'; DELETE FROM node.artifact_upload WHERE id = '{uploadIds[1]}'");

            Assert.True(await nodeWebAPIHost.Converter.RunNodeSweepAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.SweepState, nodeWebAPIHost.HeartbeatSignal, nodeWebAPIHost.Services.GetRequiredService<DiGi.Node.Interfaces.INodeMailSender>(), nodeWebAPIHost.UserDirectory, nodeWebAPIHost.Services.GetRequiredService<TimeProvider>(), nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>()));

            Assert.Equal(new[] { uploadIds[2].ToString("N"), "keep" }.Order(StringComparer.Ordinal), Directory.GetDirectories(directory_Uploads).Select(x => Path.GetFileName(x)).Order(StringComparer.Ordinal));
            await AssertDoneAsync(CommitAsync(nodeWebAPIHost, route, token, uploadIds[2]));
        }

        /// <summary>
        /// Verifies that a part stops being read at its limits: the bytes that arrive and the bytes they unpack to, which for a bomb are far more.
        /// </summary>
        [Fact]
        public async Task ReceiveNodeArtifactPart_Limits()
        {
            byte[] bytes = Gzip(new byte[5000000]);
            string directory = Directory.CreateTempSubdirectory("DiGi.Node.xUnit").FullName;
            try
            {
                NodeArtifactPartReceipt nodeArtifactPartReceipt = await new MemoryStream(bytes).ReceiveNodeArtifactPartAsync(Path.Combine(directory, "1"), 1, bytes.Length, 5000000);
                Assert.Equal((bytes.Length, 5000000L), ((int)nodeArtifactPartReceipt.NodeArtifactPart!.StoredBytes, nodeArtifactPartReceipt.NodeArtifactPart.ContentBytes));
                Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(directory, "1")));

                MemoryStream memoryStream = new(bytes);
                nodeArtifactPartReceipt = await memoryStream.ReceiveNodeArtifactPartAsync(Path.Combine(directory, "2"), 1, bytes.Length, 100000);
                Assert.True(nodeArtifactPartReceipt.IsTooLarge && nodeArtifactPartReceipt.NodeArtifactPart is null);

                nodeArtifactPartReceipt = await new MemoryStream(bytes).ReceiveNodeArtifactPartAsync(Path.Combine(directory, "3"), 1, bytes.Length - 1, 5000000);
                Assert.True(nodeArtifactPartReceipt.IsTooLarge && nodeArtifactPartReceipt.NodeArtifactPart is null);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
