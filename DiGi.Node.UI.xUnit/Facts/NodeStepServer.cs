using DiGi.Core.Interfaces;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Against the real routes and in the real sandbox: a step gets its objects and its file, runs, and its outputs are on the server when its job succeeds, though a part and the answer to a commit were lost. The next step reads the objects the first one made, takes the file from the cache, and delivers after its claim has expired.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeStepServer_TwoStepsAndALateDelivery()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;
            using SandboxHarness sandboxHarness = new();
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string typeName = typeof(NodeSandboxObject).FullName!;

            // Another content in every run, because runs share the database and the folder of the server.
            double number = RandomNumberGenerator.GetInt32(1, 1000000000);
            byte[] content_Weather = Encoding.UTF8.GetBytes(string.Join("\n", Enumerable.Range(0, 200).Select(x => Guid.NewGuid())));
            string sha256_Models = await nodeServerFixture.InsertObjectsAsync(Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String((IEnumerable<ISerializableObject>)[new NodeSandboxObject(number), new NodeSandboxObject(2)])!), typeName, 2);
            string sha256_Weather = await nodeServerFixture.UploadFileAsync(content_Weather, "weather.csv");

            // The start of the file is there from an earlier try, so the server has to send only the rest.
            (_, byte[] stored, string eTag) = await nodeServerFixture.DownloadAsync(sha256_Weather);
            string directory_Artifacts = Directory.CreateDirectory(Path.Combine(nodeServerFixture.DirectoryPath, "artifacts")).FullName;
            File.WriteAllBytes(Path.Combine(directory_Artifacts, sha256_Weather + ".partial"), stored[..1000]);
            File.WriteAllText(Path.Combine(directory_Artifacts, sha256_Weather + ".etag"), eTag);

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            List<(string Name, string? Range)> downloads = [];
            nodeFaultHandler.Override = (x, route) =>
            {
                if (route.Contains("/artifacts/", StringComparison.Ordinal))
                {
                    downloads.Add((Path.GetFileName(route), x.Headers.Range?.ToString()));
                }

                return null;
            };

            Guid jobId = await offerAsync(sha256_Models);
            WindowsNodeWorkerHost? windowsNodeWorkerHost = null;
            try
            {
                await using NodeServerTray nodeServerTray = NodeServerTray.Start(nodeServerFixture, x =>
                {
                    NodeSettingOptions nodeSettingOptions = new() { MinFreeDiskGiB = 0 };
                    NodePackageCache nodePackageCache = new(nodeServerFixture.DirectoryPath, new NodeJobChannel(x, nodeWebAPIClient), [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))], () => nodeSettingOptions);
                    windowsNodeWorkerHost = new WindowsNodeWorkerHost(sandboxHarness.Launcher, nodePackageCache, new NodeArtifactCache(nodeServerFixture.DirectoryPath, nodeWebAPIClient, () => nodeSettingOptions), Canary(sandboxHarness), CanarySourcePath, 90, "1.0.0") { NodeOutboxStore = new NodeOutboxStore(nodeServerFixture.DirectoryPath) };
                    return windowsNodeWorkerHost;
                });
                nodeServerTray.NodeJobManager.ActivityChanged += (_, _) => nodeServerTray.NodeHeartbeatLoop.Signal();

                bool isPartLost = false;
                bool isCommitLost = false;
                bool isClaimHeld = false;
                Guid jobId_Late = Guid.Empty;
                bool isOffline = false;
                nodeServerTray.NodeFaultHandler.Override = (x, route) =>
                {
                    // The part never arrives; the commit does, and only its answer is lost.
                    if (!isPartLost && route.EndsWith("/parts/1", StringComparison.Ordinal))
                    {
                        isPartLost = true;
                        nodeServerTray.NodeFaultHandler.Fail(-1, false);
                    }
                    else if (!isCommitLost && route.EndsWith("/commit", StringComparison.Ordinal))
                    {
                        isCommitLost = true;
                        nodeServerTray.NodeFaultHandler.Fail(-1, true);
                    }

                    isOffline |= jobId_Late == Guid.Empty && isClaimHeld is false && route.EndsWith("/deliver", StringComparison.Ordinal) && !route.Contains(jobId.ToString(), StringComparison.Ordinal);
                    if (isOffline && route.StartsWith("node/jobs/", StringComparison.Ordinal))
                    {
                        throw new HttpRequestException("The network is gone.");
                    }

                    return isClaimHeld && route.EndsWith("/claim", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.NoContent) : null;
                };

                await untilAsync(jobId, NodeJobStatus.Succeeded);
                Assert.True(isPartLost && isCommitLost);
                await UntilAsync(() => nodeServerTray.NodeJobManager.HeldJobs().Count == 0);

                JsonNode outputs = JsonNode.Parse((string)(await nodeServerFixture.ScalarAsync($"SELECT outputs::text FROM node.job WHERE id = '{jobId}'"))!)!;
                Assert.Equal(sha256_Weather, (string?)Assert.Single(outputs["con"]!.AsArray()));
                string sha256_Doubled = (string)Assert.Single(outputs["doubled"]!.AsArray())!;
                Assert.Equal([2 * number, 4], await numbersAsync(sha256_Doubled));
                Assert.Equal(content_Weather, (await nodeServerFixture.DownloadAsync(sha256_Weather)).Content);
                Assert.Equal(2L, await nodeServerFixture.ScalarAsync($"SELECT count(*) FROM node.artifact_upload WHERE job_id = '{jobId}'"));

                isClaimHeld = true;
                Guid jobId_Second = await offerAsync(sha256_Doubled);
                isClaimHeld = false;
                nodeServerTray.NodeHeartbeatLoop.Signal();
                await UntilAsync(() => isOffline);
                await nodeServerFixture.ExpireJobAsync(jobId_Second);
                Assert.Equal((NodeJobStatus.Expired, 1), await nodeServerFixture.JobAsync(jobId_Second));
                Assert.Equal(0L, await nodeServerFixture.ScalarAsync($"SELECT count(*) FROM node.artifact_upload WHERE job_id = '{jobId_Second}'"));

                jobId_Late = jobId_Second;
                isOffline = false;
                await untilAsync(jobId_Second, NodeJobStatus.Succeeded);
                Assert.Equal(true, await nodeServerFixture.ScalarAsync($"SELECT finished_late FROM node.job WHERE id = '{jobId_Second}'"));
                Assert.Equal([4 * number, 8], await numbersAsync((string)(await nodeServerFixture.ScalarAsync($"SELECT outputs->'doubled'->>0 FROM node.job WHERE id = '{jobId_Second}'"))!));

                await UntilAsync(() => new NodeOutboxStore(nodeServerFixture.DirectoryPath).Entries().Count == 0);
                Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(nodeServerFixture.DirectoryPath, "outbox")));
                Assert.Equal(new[] { (sha256_Models, null), (sha256_Weather, "bytes=1000-"), (sha256_Doubled, (string?)null) }.Order(), downloads.Order());
            }
            finally
            {
                windowsNodeWorkerHost?.Dispose();
            }

            async Task<Guid> offerAsync(string sha256)
            {
                (string Path, byte[] Bytes)[] files = [("lib/Step.dll", File.ReadAllBytes(typeof(NodeSandboxStep).Assembly.Location)), ("lib/DiGi.Core.dll", File.ReadAllBytes(typeof(ISerializableObject).Assembly.Location))];
                JsonObject jsonObject = PackageHarness.Manifest(files, packageKind: PackageKind.Step, type: typeof(NodeSandboxStep).FullName, name: "UIStepFact" + Guid.NewGuid().ToString("N")).ToJsonObject()!;
                JsonObject jsonObject_Step = StepManifest(typeof(NodeSandboxStep), NodeSandboxMode.Lpac).ToJsonObject()!;
                jsonObject["Inputs"] = jsonObject_Step["Inputs"]!.DeepClone();
                jsonObject["Outputs"] = jsonObject_Step["Outputs"]!.DeepClone();
                jsonObject["TypeNames"] = new JsonArray(typeName);

                // One try, so that the job expires instead of going back to the queue.
                jsonObject["Execution"] = new PackageExecution(true, true, 1, false).ToJsonObject();
                byte[] bytes_Manifest = new PackageManifest(jsonObject).ToSystem_Bytes()!;
                NodeStepRequest nodeStepRequest = new("{\"do\":\"sum\"}", [new NodeStepRequestInput("models", NodeArtifactKind.Object, 1, 1, [sha256], null, null), new NodeStepRequestInput("weather", NodeArtifactKind.File, 1, 1, [sha256_Weather], ["weather.csv"], ["text/csv"])]);
                return await nodeServerFixture.OfferJobAsync(nodeId, bytes_Manifest, eCDsa.SignData(bytes_Manifest, HashAlgorithmName.SHA256), PackageZip(bytes_Manifest, files), Core.Convert.ToSystem_String((ISerializableObject)nodeStepRequest)!, [sha256, sha256_Weather]);
            }

            async Task<IEnumerable<double>> numbersAsync(string sha256) => Core.Convert.ToDiGi<NodeSandboxObject>(Encoding.UTF8.GetString((await nodeServerFixture.DownloadAsync(sha256)).Content))!.Select(x => x!.Number);

            // A job that ends in another way says why.
            async Task untilAsync(Guid jobId, NodeJobStatus nodeJobStatus)
            {
                await UntilJobValueAsync(nodeServerFixture, $"SELECT count(*) FROM node.job WHERE id = '{jobId}' AND status IN ({(int)NodeJobStatus.Succeeded}, {(int)NodeJobStatus.Failed})", 1);
                Assert.True((await nodeServerFixture.JobAsync(jobId)).Status == nodeJobStatus, (string?)await nodeServerFixture.ScalarAsync($"SELECT concat_ws(' ', status, reason, error_type, error_message) FROM node.job WHERE id = '{jobId}'"));
            }
        }
    }
}
