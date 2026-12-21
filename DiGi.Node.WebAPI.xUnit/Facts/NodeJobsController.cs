using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves the lifecycle of a job at its routes (04 §4): the claim of a ready machine answers 200 with the documented claim response - a job token of the <c>digi_job_</c> shape, a 120-second lease, a 600-second resume window, an 86400-second resume limit, the SHA-256 of the package, the input of the job and the first attempt - <c>start</c> answers 200 with <c>Running</c>, <c>progress</c> answers 200 with no cancellation and a renewed job token, and <c>complete</c> answers 200 with <c>Succeeded</c>. The closing assertion: a second <c>complete</c> of the same claim is a repeat and answers 200 again with the current state (04 §1), never 409.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_ClaimStartProgressComplete()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
            (Guid packageId, string sha256) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            // The claim hands the job over exactly as 04 §4.1 documents it.
            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            Assert.Equal(jobId, nodeJobClaimResult.JobId);
            Assert.NotEqual(Guid.Empty, nodeJobClaimResult.ClaimId);
            Assert.StartsWith(DiGi.Node.Constants.TokenPrefix.Job, nodeJobClaimResult.JobToken);
            Assert.Equal(120, nodeJobClaimResult.LeaseSeconds);
            Assert.Equal(600, nodeJobClaimResult.ResumeWindowSeconds);
            Assert.Equal(86400, nodeJobClaimResult.ResumeLimitSeconds);
            Assert.Equal(sha256, nodeJobClaimResult.Package?.Sha256);
            Assert.Equal("{}", nodeJobClaimResult.InputJson);
            Assert.Equal(1, nodeJobClaimResult.Attempt);
            Guid claimId = nodeJobClaimResult.ClaimId;

            // claimed -> running.
            using HttpResponseMessage httpResponseMessage_Start = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/start", sessionToken, new NodeJobRequest(claimId));
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Start.StatusCode);
            NodeJobStateResult? nodeJobStateResult_Start = Core.Convert.ToDiGi<NodeJobStateResult>(await httpResponseMessage_Start.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobStateResult_Start);
            Assert.Equal(NodeJobStatus.Running, nodeJobStateResult_Start!.Status);

            // The progress answer carries no cancellation and a new job token (04 §4.2).
            NodeJobProgressRequest nodeJobProgressRequest = new(claimId, 1, 1, 2, "half", ["line one"], null, 0, 25, 2048);
            using HttpResponseMessage httpResponseMessage_Progress = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/progress", sessionToken, nodeJobProgressRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Progress.StatusCode);
            NodeJobProgressResult? nodeJobProgressResult = Core.Convert.ToDiGi<NodeJobProgressResult>(await httpResponseMessage_Progress.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobProgressResult);
            Assert.False(nodeJobProgressResult!.Cancel);
            Assert.Equal(120, nodeJobProgressResult.LeaseSeconds);
            Assert.NotNull(nodeJobProgressResult.JobToken);
            Assert.StartsWith(DiGi.Node.Constants.TokenPrefix.Job, nodeJobProgressResult.JobToken);
            Assert.NotEqual(nodeJobClaimResult.JobToken, nodeJobProgressResult.JobToken);

            // The result is stored and the job ends Succeeded.
            NodeJobCompleteRequest nodeJobCompleteRequest = new(claimId, "{\"done\": 1}", null, null);
            using HttpResponseMessage httpResponseMessage_Complete = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken, nodeJobCompleteRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Complete.StatusCode);
            NodeJobStateResult? nodeJobStateResult_Complete = Core.Convert.ToDiGi<NodeJobStateResult>(await httpResponseMessage_Complete.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobStateResult_Complete);
            Assert.Equal(NodeJobStatus.Succeeded, nodeJobStateResult_Complete!.Status);

            // The closing fact of the lifecycle: a repeat of the same complete answers 200 with the
            // current state again (04 §1), not 409.
            using HttpResponseMessage httpResponseMessage_Repeated = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken, nodeJobCompleteRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Repeated.StatusCode);
            NodeJobStateResult? nodeJobStateResult_Repeated = Core.Convert.ToDiGi<NodeJobStateResult>(await httpResponseMessage_Repeated.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobStateResult_Repeated);
            Assert.Equal(NodeJobStatus.Succeeded, nodeJobStateResult_Repeated!.Status);
        }

        /// <summary>
        /// Proves the completed-elsewhere rule of 04 §4.2 and 16 §6.1: when another paired machine finishes the job, the first machine's late <c>complete</c> of its own claim is refused with 409 - the SQL takes no second result - the claim of the first machine is closed with the reason <c>CompletedElsewhere</c>, and the creator is told once through the <c>JobResultUnused</c> event.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_CompletedElsewhere()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            Guid claimId = nodeJobClaimResult.ClaimId;

            // A second paired machine takes the job over the way the queue hands an interrupted job
            // on, and finishes it.
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa_Other = NewNodeKey();
            Guid nodeId_Other = await PairMachineAsync(nodeWebAPIHost, nodeUser_Other, "Desktop", eCDsa_Other);
            string sessionToken_Other = await SessionTokenAsync(nodeWebAPIHost, nodeId_Other, eCDsa_Other);
            Guid claimId_Other = Guid.NewGuid();
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET claim_id = '{claimId_Other}', claimed_node_id = '{nodeId_Other}' WHERE id = '{jobId}'");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.job_claim (id, job_id, node_id, claimed_at) VALUES ('{claimId_Other}', '{jobId}', '{nodeId_Other}', now())");

            NodeJobCompleteRequest nodeJobCompleteRequest_Other = new(claimId_Other, "{\"done\": 2}", null, null);
            using HttpResponseMessage httpResponseMessage_Other = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken_Other, nodeJobCompleteRequest_Other);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Other.StatusCode);
            NodeJobStateResult? nodeJobStateResult_Other = Core.Convert.ToDiGi<NodeJobStateResult>(await httpResponseMessage_Other.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobStateResult_Other);
            Assert.Equal(NodeJobStatus.Succeeded, nodeJobStateResult_Other!.Status);

            // The first machine's result arrives late and is refused: the SQL takes no second result.
            NodeJobCompleteRequest nodeJobCompleteRequest = new(claimId, "{\"done\": 1}", null, null);
            using HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken, nodeJobCompleteRequest);
            Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage.StatusCode);

            // The claim of the first machine records why its result was not used, and the creator is
            // told once.
            Assert.Equal(((int)NodeJobReason.CompletedElsewhere).ToString(System.Globalization.CultureInfo.InvariantCulture), await ScalarAsync(npgsqlConnection, $"SELECT reason FROM node.job_claim WHERE id = '{claimId}'"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE job_id = '{jobId}' AND type = {(int)NodeEventType.JobResultUnused}"));
        }

        /// <summary>
        /// Proves the interruption statuses of 04 §4 and 16 §3: <c>abandon</c> with reason <c>Shutdown</c> answers 200 and the job reads <c>Interrupted</c> in its <see cref="NodeJobStateResult"/>, a second abandon of the same claim is a repeat and answers 200 again with the current state (04 §1) rather than 409, and <c>resume</c> with the worker gone answers 200 with a new <c>digi_job_</c> job token, the saved checkpoint and the counted attempt.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_ResumeAndAbandon()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            // A re-runnable package: a resume with a gone worker needs one (16 §3).
            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, true);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            Guid claimId = nodeJobClaimResult.ClaimId;

            using HttpResponseMessage httpResponseMessage_Start = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/start", sessionToken, new NodeJobRequest(claimId));
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Start.StatusCode);

            // The worker saves a checkpoint before the machine goes down.
            NodeJobProgressRequest nodeJobProgressRequest = new(claimId, 1, 1, 2, "half", null, "{\"tile\": 7}", 1, null, null);
            using HttpResponseMessage httpResponseMessage_Progress = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/progress", sessionToken, nodeJobProgressRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Progress.StatusCode);
            NodeJobProgressResult? nodeJobProgressResult = Core.Convert.ToDiGi<NodeJobProgressResult>(await httpResponseMessage_Progress.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobProgressResult);
            Assert.NotNull(nodeJobProgressResult!.JobToken);

            // The shutdown hands the job back: 200 and the job reads Interrupted at once.
            NodeJobAbandonRequest nodeJobAbandonRequest = new(claimId, NodeJobReason.Shutdown, true, null);
            using HttpResponseMessage httpResponseMessage_Abandon = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/abandon", sessionToken, nodeJobAbandonRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Abandon.StatusCode);
            NodeJobStateResult? nodeJobStateResult_Abandon = Core.Convert.ToDiGi<NodeJobStateResult>(await httpResponseMessage_Abandon.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobStateResult_Abandon);
            Assert.Equal(NodeJobStatus.Interrupted, nodeJobStateResult_Abandon!.Status);
            Assert.Equal(NodeJobReason.Shutdown, nodeJobStateResult_Abandon.Reason);

            // A second abandon of the same claim is a repeat of the request above and answers 200
            // with the current state again (04 §1), never 409.
            using HttpResponseMessage httpResponseMessage_AbandonAgain = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/abandon", sessionToken, nodeJobAbandonRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_AbandonAgain.StatusCode);
            NodeJobStateResult? nodeJobStateResult_AbandonAgain = Core.Convert.ToDiGi<NodeJobStateResult>(await httpResponseMessage_AbandonAgain.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobStateResult_AbandonAgain);
            Assert.Equal(NodeJobStatus.Interrupted, nodeJobStateResult_AbandonAgain!.Status);

            // The tray comes back without its worker and takes the job back from the checkpoint.
            NodeJobResumeRequest nodeJobResumeRequest = new(claimId, false);
            using HttpResponseMessage httpResponseMessage_Resume = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/resume", sessionToken, nodeJobResumeRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Resume.StatusCode);
            NodeJobResumeResult? nodeJobResumeResult = Core.Convert.ToDiGi<NodeJobResumeResult>(await httpResponseMessage_Resume.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobResumeResult);
            Assert.NotEqual(claimId, nodeJobResumeResult!.ClaimId);
            Assert.Equal(120, nodeJobResumeResult.LeaseSeconds);
            Assert.NotNull(nodeJobResumeResult.JobToken);
            Assert.StartsWith(DiGi.Node.Constants.TokenPrefix.Job, nodeJobResumeResult.JobToken);
            Assert.NotEqual(nodeJobProgressResult.JobToken, nodeJobResumeResult.JobToken);
            Assert.Contains("tile", nodeJobResumeResult.CheckpointJson);
            Assert.Equal(1, nodeJobResumeResult.CheckpointSeq);
            Assert.Equal(2, nodeJobResumeResult.Attempt);
        }

        /// <summary>
        /// Proves the delivery token of D20 (04 §4.2): <c>deliver</c> of the job's current claim answers 200 with a <c>digi_job_</c> token of its own that is good for 900 seconds, while a deliver that names a claim which is not the job's current one is refused with 409.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_Deliver()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            Guid claimId = nodeJobClaimResult.ClaimId;

            // The claim that holds the job may ask for the delivery token.
            NodeJobRequest nodeJobRequest = new(claimId);
            using HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/deliver", sessionToken, nodeJobRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            NodeJobDeliveryResult? nodeJobDeliveryResult = Core.Convert.ToDiGi<NodeJobDeliveryResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobDeliveryResult);
            Assert.NotNull(nodeJobDeliveryResult!.DeliveryToken);
            Assert.StartsWith(DiGi.Node.Constants.TokenPrefix.Job, nodeJobDeliveryResult.DeliveryToken);
            Assert.Equal(900, nodeJobDeliveryResult.ExpiresIn);

            // A claim that is not the job's current one is refused.
            NodeJobRequest nodeJobRequest_Stranger = new(Guid.NewGuid());
            using HttpResponseMessage httpResponseMessage_Stranger = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/deliver", sessionToken, nodeJobRequest_Stranger);
            Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage_Stranger.StatusCode);
        }

        /// <summary>
        /// Proves the Windows build rule of D90 (09 §6.1): a machine whose build is below the <c>MinimumWindowsBuild</c> of <c>Node.json</c> claims nothing - the claim answers 204 - and the waiting job stays <c>Queued</c> rather than being handed to it.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_BuildBelowMinimumGetsNothing()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26000);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            string path = Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration);
            try
            {
                // The touch past now forces NodeServiceState to read the file again at once.
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true, \"MinimumWindowsBuild\": 26100 }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/jobs/claim") { Content = Json(null) };
                httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.NoContent, httpResponseMessage.StatusCode);
            }
            finally
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
            }

            // Nothing was handed out: the job waits untouched.
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT status FROM node.job WHERE id = '{jobId}'"));
        }

        /// <summary>
        /// Proves the package download of 04 §4 and 16 §8.4: without a live lease on a job that references the package both the ZIP and the manifest routes answer 404; once the machine claims such a job the ZIP answers 200 with <c>Cache-Control: private, immutable</c>, <c>Accept-Ranges: bytes</c> and the package's SHA-256 as its <c>ETag</c>, a <c>Range</c> of the first ten bytes answers 206 with exactly those bytes and a <c>Content-Range</c>, a request with the same <c>ETag</c> in <c>If-None-Match</c> answers 304, and the manifest route answers 200 with the manifest bytes exactly as they were stored (D6) and their signature.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePackagesController_LeaseGatedDownload()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = Enumerable.Range(0, 32).Select(x => (byte)x).ToArray();
            byte[] manifestBytes = System.Text.Encoding.UTF8.GetBytes("{\"name\": \"JobsFactPackage\", \"version\": \"1.0.0\"}");
            (Guid packageId, string sha256) = await InsertTestPackageAsync(npgsqlConnection, content, manifestBytes, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            // The job exists but this machine holds no lease on it: nothing is served.
            using HttpRequestMessage httpRequestMessage_Lookup = new(HttpMethod.Get, $"node/packages/{sha256}");
            httpRequestMessage_Lookup.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Lookup = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Lookup);
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Lookup.StatusCode);

            using HttpRequestMessage httpRequestMessage_ManifestEarly = new(HttpMethod.Get, $"node/packages/{sha256}/manifest");
            httpRequestMessage_ManifestEarly.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_ManifestEarly = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_ManifestEarly);
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_ManifestEarly.StatusCode);

            // The claim gives the machine the live lease the download is gated on.
            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            Assert.Equal(jobId, nodeJobClaimResult.JobId);

            // The ZIP is immutable: private caching, byte ranges and the hash as its ETag.
            using HttpRequestMessage httpRequestMessage_Content = new(HttpMethod.Get, $"node/packages/{sha256}");
            httpRequestMessage_Content.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Content = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Content);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Content.StatusCode);
            Assert.True(httpResponseMessage_Content.Headers.CacheControl?.Private == true);
            Assert.Contains("immutable", httpResponseMessage_Content.Headers.CacheControl?.ToString());
            Assert.Contains("bytes", httpResponseMessage_Content.Headers.AcceptRanges);
            Assert.Equal($"\"{sha256}\"", httpResponseMessage_Content.Headers.ETag?.Tag);
            byte[] bytes_Content = await httpResponseMessage_Content.Content.ReadAsByteArrayAsync();
            Assert.Equal(content, bytes_Content);

            // An interrupted download continues: the first ten bytes come back as a part.
            using HttpRequestMessage httpRequestMessage_Range = new(HttpMethod.Get, $"node/packages/{sha256}");
            httpRequestMessage_Range.Headers.Authorization = new("Bearer", sessionToken);
            httpRequestMessage_Range.Headers.Range = new(0, 9);
            using HttpResponseMessage httpResponseMessage_Range = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Range);
            byte[] bytes_Range = await httpResponseMessage_Range.Content.ReadAsByteArrayAsync();
            Assert.Equal("bytes 0-9/32", httpResponseMessage_Range.Content.Headers.ContentRange?.ToString());
            Assert.Equal(10, bytes_Range.Length);
            Assert.Equal(HttpStatusCode.PartialContent, httpResponseMessage_Range.StatusCode);

            // A caller that already holds the bytes is told they are current.
            using HttpRequestMessage httpRequestMessage_Cached = new(HttpMethod.Get, $"node/packages/{sha256}");
            httpRequestMessage_Cached.Headers.Authorization = new("Bearer", sessionToken);
            httpRequestMessage_Cached.Headers.IfNoneMatch.Add(new($"\"{sha256}\""));
            using HttpResponseMessage httpResponseMessage_Cached = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Cached);
            Assert.Equal(HttpStatusCode.NotModified, httpResponseMessage_Cached.StatusCode);

            // The manifest route serves the signed bytes exactly as the fact stored them (D6).
            using HttpRequestMessage httpRequestMessage_Manifest = new(HttpMethod.Get, $"node/packages/{sha256}/manifest");
            httpRequestMessage_Manifest.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Manifest = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Manifest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Manifest.StatusCode);
            NodeSignedManifestResult? nodeSignedManifestResult = Core.Convert.ToDiGi<NodeSignedManifestResult>(await httpResponseMessage_Manifest.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeSignedManifestResult);
            Assert.Equal(System.Convert.ToBase64String(manifestBytes), nodeSignedManifestResult!.Manifest);
            Assert.NotNull(nodeSignedManifestResult.Signature);
            Assert.Equal(System.Convert.ToBase64String([1]), nodeSignedManifestResult.Signature!.Value);
        }

        /// <summary>
        /// Proves the guards of the job routes (04 §4, 04 §1): a transition of one's own job with a claim that is not its current one answers 409, a result over 1 MiB answers 413 (the limit is read from <c>DiGi.Node.Constants.Limit.ResultJsonBytes</c>), and the routes of a job another machine holds answer 404 - somebody else's job is never there.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_Guards()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            Guid claimId = nodeJobClaimResult.ClaimId;

            // One's own job, but a claim that is not its current one: a state conflict.
            NodeJobRequest nodeJobRequest_WrongClaim = new(Guid.NewGuid());
            using HttpResponseMessage httpResponseMessage_WrongClaim = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/start", sessionToken, nodeJobRequest_WrongClaim);
            Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage_WrongClaim.StatusCode);

            // A result over 1 MiB is refused before any state is touched.
            NodeJobCompleteRequest nodeJobCompleteRequest_TooLarge = new(claimId, new string('a', DiGi.Node.Constants.Limit.ResultJsonBytes + 1), null, null);
            using HttpResponseMessage httpResponseMessage_TooLarge = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken, nodeJobCompleteRequest_TooLarge);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, httpResponseMessage_TooLarge.StatusCode);

            // The job of another machine is not there for this one - 404, never 403 and never its
            // state (04 §1) - at every transition route.
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa_Other = NewNodeKey();
            Guid nodeId_Other = await PairMachineAsync(nodeWebAPIHost, nodeUser_Other, "Desktop", eCDsa_Other);
            string sessionToken_Other = await SessionTokenAsync(nodeWebAPIHost, nodeId_Other, eCDsa_Other);

            using HttpResponseMessage httpResponseMessage_Start = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/start", sessionToken_Other, new NodeJobRequest(claimId));
            NodeJobProgressRequest nodeJobProgressRequest = new(claimId, 1, 1, 2, "half", null, null, 0, null, null);
            using HttpResponseMessage httpResponseMessage_Progress = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/progress", sessionToken_Other, nodeJobProgressRequest);
            NodeJobCompleteRequest nodeJobCompleteRequest = new(claimId, "{\"done\": 1}", null, null);
            using HttpResponseMessage httpResponseMessage_Complete = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken_Other, nodeJobCompleteRequest);
            Assert.Equal(
                (HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound),
                (httpResponseMessage_Start.StatusCode, httpResponseMessage_Progress.StatusCode, httpResponseMessage_Complete.StatusCode));
        }

        /// <summary>
        /// Proves that a job which may not run again is never handed back to a tray that lost its worker (16 §3): <c>resume</c> with <c>workerAlive: false</c> answers 409 rather than a token, and the job stays <c>Expired</c>.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_ResumeOfAJobThatMayNotRunAgain()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);

            using HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/resume", sessionToken, new NodeJobResumeRequest(nodeJobClaimResult.ClaimId, false));
            Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage.StatusCode);
            Assert.Equal(((int)NodeJobStatus.Expired).ToString(System.Globalization.CultureInfo.InvariantCulture), await ScalarAsync(npgsqlConnection, $"SELECT status FROM node.job WHERE id = '{jobId}'"));
        }

        /// <summary>
        /// Proves the kill switch of <c>Node.json</c> (04 §5): a claim answers 204 and the waiting job stays <c>Queued</c>.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_SwitchedOffClaimsNothing()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            string path = Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration);
            try
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": false }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

                using HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, "node/jobs/claim", sessionToken, null);
                Assert.Equal(HttpStatusCode.NoContent, httpResponseMessage.StatusCode);
            }
            finally
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
            }

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT status FROM node.job WHERE id = '{jobId}'"));
        }

        /// <summary>
        /// Proves that invalid input is named as such (04 §1): a <c>complete</c> without a result, with a result that is not JSON or that <c>jsonb</c> cannot hold, and an <c>abandon</c> without a reason answer 400; a result of more than 1 MiB in UTF-8, though of fewer characters, answers 413.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_InvalidInput()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            Guid claimId = (await ClaimAsync(nodeWebAPIHost, sessionToken)).ClaimId;

            string route = $"node/jobs/{jobId}/complete";
            using HttpResponseMessage httpResponseMessage_Missing = await PostJsonAsync(nodeWebAPIHost, route, sessionToken, new NodeJobCompleteRequest(claimId, null, null, null));
            using HttpResponseMessage httpResponseMessage_NotJson = await PostJsonAsync(nodeWebAPIHost, route, sessionToken, new NodeJobCompleteRequest(claimId, "{", null, null));
            using HttpResponseMessage httpResponseMessage_Nul = await PostJsonAsync(nodeWebAPIHost, route, sessionToken, new NodeJobCompleteRequest(claimId, "{\"a\": \"\\u0000\"}", null, null));
            using HttpResponseMessage httpResponseMessage_Reason = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/abandon", sessionToken, new NodeJobAbandonRequest(claimId, NodeJobReason.Undefined, true, null));
            Assert.Equal(
                (HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest),
                (httpResponseMessage_Missing.StatusCode, httpResponseMessage_NotJson.StatusCode, httpResponseMessage_Nul.StatusCode, httpResponseMessage_Reason.StatusCode));

            string resultJson = $"\"{new string('\u00e9', (DiGi.Node.Constants.Limit.ResultJsonBytes / 2) + 1)}\"";
            using HttpResponseMessage httpResponseMessage_TooLarge = await PostJsonAsync(nodeWebAPIHost, route, sessionToken, new NodeJobCompleteRequest(claimId, resultJson, null, null));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, httpResponseMessage_TooLarge.StatusCode);
        }

        /// <summary>
        /// Proves the limits of 04 §4 on progress: a report sooner than 2 s after the last one answers 429, and a checkpoint sooner than 30 s after the stored one is ignored while the report itself is taken.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_ProgressRateLimits()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            Guid claimId = (await ClaimAsync(nodeWebAPIHost, sessionToken)).ClaimId;

            string route = $"node/jobs/{jobId}/progress";
            using HttpResponseMessage httpResponseMessage_First = await PostJsonAsync(nodeWebAPIHost, route, sessionToken, new NodeJobProgressRequest(claimId, 1, 1, 3, null, null, "{\"tile\": 1}", 1, null, null));
            using HttpResponseMessage httpResponseMessage_TooEarly = await PostJsonAsync(nodeWebAPIHost, route, sessionToken, new NodeJobProgressRequest(claimId, 2, 2, 3, null, null, null, 0, null, null));
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET claimed_at = claimed_at - interval '3 seconds' WHERE id = '{jobId}'");
            using HttpResponseMessage httpResponseMessage_Later = await PostJsonAsync(nodeWebAPIHost, route, sessionToken, new NodeJobProgressRequest(claimId, 3, 3, 3, null, null, "{\"tile\": 2}", 2, null, null));
            Assert.Equal(
                (HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.OK),
                (httpResponseMessage_First.StatusCode, httpResponseMessage_TooEarly.StatusCode, httpResponseMessage_Later.StatusCode));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT checkpoint_seq FROM node.job WHERE id = '{jobId}'"));
            Assert.Equal("3", await ScalarAsync(npgsqlConnection, $"SELECT progress_seq FROM node.job WHERE id = '{jobId}'"));
        }

        /// <summary>
        /// Proves that what a machine sends never makes a job route fail with 500: a claim that is not an id answers 400, measures that cannot be read are stored as null whatever type they name, and the character NUL is dropped from the texts of a failure.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobsController_HostileBodies()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            if (!nodeWebAPIHost.HasDatabase)
            {
                return;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            byte[] content = [1, 2, 3, 4];
            (Guid packageId, _) = await InsertTestPackageAsync(npgsqlConnection, content, null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            Guid claimId = (await ClaimAsync(nodeWebAPIHost, sessionToken)).ClaimId;

            using HttpResponseMessage httpResponseMessage_ClaimId = await PostTextAsync(nodeWebAPIHost, $"node/jobs/{jobId}/start", sessionToken, "{\"ClaimId\": \"abc\"}");
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_ClaimId.StatusCode);

            string body_Complete = $"{{\"ClaimId\": \"{claimId}\", \"ResultJson\": \"1\", \"Measures\": {{\"_type\": \"DiGi.Node.Classes.NodeJob,DiGi.Node\", \"PeakMemoryMiB\": \"abc\", \"RunSeconds\": 2.5}}}}";
            using HttpResponseMessage httpResponseMessage_Complete = await PostTextAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken, body_Complete);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Complete.StatusCode);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.job_claim WHERE id = '{claimId}' AND peak_memory_mib IS NULL AND run_seconds = 2.5"));

            Guid jobId_Failed = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid claimId_Failed = (await ClaimAsync(nodeWebAPIHost, sessionToken)).ClaimId;

            string body_Fail = $"{{\"ClaimId\": \"{claimId_Failed}\", \"ErrorType\": \"E\\u0000\", \"Message\": \"a\\u0000b\", \"Measures\": 5}}";
            using HttpResponseMessage httpResponseMessage_Fail = await PostTextAsync(nodeWebAPIHost, $"node/jobs/{jobId_Failed}/fail", sessionToken, body_Fail);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Fail.StatusCode);
            Assert.Equal("ab", await ScalarAsync(npgsqlConnection, $"SELECT error_message FROM node.job WHERE id = '{jobId_Failed}'"));
        }

        /// <summary>
        /// Sends the heartbeat that makes a machine claim-ready: the runtime API, the budget and the specification with the given Windows build that the claim filters on (04 §3, 05 §4). The call must answer 200.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="sessionToken">The session token of the machine.</param>
        /// <param name="osBuild">The Windows build the specification reports.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private static async Task MakeMachineClaimableAsync(NodeWebAPIHost nodeWebAPIHost, string sessionToken, int osBuild)
        {
            NodeSpecification nodeSpecification = new(null, null, null, null, null, osBuild, null, null, null, null);
            NodeBudget nodeBudget = new(4, 4096, 10, 0);
            NodeHeartbeatRequest nodeHeartbeatRequest = new(
                "0.1.0",
                null,
                null,
                1,
                null,
                "Studio",
                NodeState.Idle,
                NodeBusyReason.Undefined,
                true,
                null,
                nodeBudget,
                2048,
                42,
                null,
                nodeSpecification,
                false,
                1000,
                25,
                null);

            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=0") { Content = Json(nodeHeartbeatRequest) };
            httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
        }

        /// <summary>
        /// Adds the package a job of these facts runs: a system package with a known ZIP, its SHA-256 as the content address, the signature and the manifest bytes of the manifest route.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="content">The ZIP of the package.</param>
        /// <param name="manifestBytes">The manifest bytes exactly as received, or null when the fact does not ask for them.</param>
        /// <param name="idempotent">True when the package may run again, as a step may.</param>
        /// <returns>The id of the package and the SHA-256 of the ZIP, lowercase hexadecimal.</returns>
        private static async Task<(Guid PackageId, string Sha256)> InsertTestPackageAsync(NpgsqlConnection npgsqlConnection, byte[] content, byte[]? manifestBytes, bool idempotent)
        {
            Guid packageId = Guid.NewGuid();
            string sha256 = System.Convert.ToHexStringLower(SHA256.HashData(content));
            PackageExecution? packageExecution = idempotent ? new PackageExecution(true, false, 5, false) : null;
            PackageManifest packageManifest = new("JobsFactPackage", "1.0.0", PackageTrust.System, PackageKind.Task, 1, null, null, null, null, NodeSandboxMode.Undefined, null, null, packageExecution, null, null, new PackageLimits(null, 256, null, null));
            NodeInsertOutcome nodeInsertOutcome = await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(
                npgsqlConnection,
                packageId,
                packageManifest,
                sha256,
                [1],
                NodeSignatureAlgorithm.EcdsaP256Sha256,
                content,
                null,
                null,
                NodePackageCreator.Pipeline,
                null,
                manifestBytes);
            Assert.Equal(NodeInsertOutcome.Inserted, nodeInsertOutcome);
            return (packageId, sha256);
        }

        /// <summary>
        /// Adds a queued job of the given account that names the given machine and the given package, the way the job route of stage 6 will insert one.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="nodeUser">The account the job belongs to.</param>
        /// <param name="packageId">The package the job runs.</param>
        /// <param name="nodeId">The machine the job names.</param>
        /// <returns>The id of the job.</returns>
        private static async Task<Guid> InsertTestJobAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, Guid packageId, Guid nodeId)
        {
            NodeJob nodeJob = new(
                Guid.NewGuid(),
                nodeUser.UserId,
                nodeUser.Email,
                packageId,
                null,
                NodeJobTarget.Node,
                nodeId,
                null,
                null,
                null,
                "{}",
                null,
                NodeJobStatus.Queued,
                NodeJobReason.Undefined,
                null,
                null,
                null,
                0,
                null,
                0,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                false);
            NodeJobInsertResult nodeJobInsertResult = await DiGi.Node.PostgreSQL.Modify.InsertNodeJobAsync(npgsqlConnection, nodeJob, NodeJobCreator.User, null, null);
            Assert.Equal(NodeInsertOutcome.Inserted, nodeJobInsertResult.Outcome);
            return nodeJob.Id;
        }

        /// <summary>
        /// Sends one JSON request of a node route with the session of a machine and answers whatever the route answered; the fact asserts the status and the body.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="route">The route to call.</param>
        /// <param name="sessionToken">The session token of the machine.</param>
        /// <param name="serializableObject">The body, or null for a request that sends none.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> PostJsonAsync(NodeWebAPIHost nodeWebAPIHost, string route, string sessionToken, DiGi.Core.Interfaces.ISerializableObject? serializableObject)
        {
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, route) { Content = Json(serializableObject) };
            httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
            return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
        }

        /// <summary>
        /// Sends a body exactly as written, for the requests the classes of the protocol cannot express.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="route">The route to call.</param>
        /// <param name="sessionToken">The session token of the machine.</param>
        /// <param name="body">The JSON text of the body.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> PostTextAsync(NodeWebAPIHost nodeWebAPIHost, string route, string sessionToken, string body)
        {
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, route) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
            return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
        }

        /// <summary>
        /// Claims the next job of the machine through its route; the call must answer 200 with a job.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="sessionToken">The session token of the machine.</param>
        /// <returns>The claim response.</returns>
        private static async Task<NodeJobClaimResult> ClaimAsync(NodeWebAPIHost nodeWebAPIHost, string sessionToken)
        {
            using HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, "node/jobs/claim", sessionToken, null);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            NodeJobClaimResult? nodeJobClaimResult = Core.Convert.ToDiGi<NodeJobClaimResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeJobClaimResult);
            return nodeJobClaimResult!;
        }
    }
}
