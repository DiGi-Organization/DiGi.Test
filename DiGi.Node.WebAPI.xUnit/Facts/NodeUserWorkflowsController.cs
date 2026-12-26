using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.WebAPI.Classes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        internal static readonly string workflowsDirectory = Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, "workflows");

        // A workflow of one step that runs over the models it is started with.
        private static NodeWorkflow RouteWorkflow(string name = "study", string packageName = "routes.simulate")
        {
            return new NodeWorkflow(name, "1.0.0", """{"type":"object","properties":{"models":{"type":"string"}},"required":["models"]}""", [new NodeWorkflowStep("simulate", packageName, "1.0.0", [new NodeWorkflowInput("model", "$item")], null, new NodeWorkflowMap("$params.models", 1), false)], null);
        }

        internal static void WriteWorkflowDefinition(string fileName, ECDsa eCDsa, NodeWorkflow nodeWorkflow, string purpose = SignaturePurpose.Workflow)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String(nodeWorkflow)!);
            PackageSignature packageSignature = new(NodeSignatureAlgorithm.EcdsaP256Sha256, "release", System.Convert.ToBase64String(eCDsa.SignData(DiGi.Node.Query.PurposeSignatureBytes(purpose, bytes)!, HashAlgorithmName.SHA256)));
            File.WriteAllText(Path.Combine(workflowsDirectory, fileName), Core.Convert.ToSystem_String(new NodeSignedContent(System.Convert.ToBase64String(bytes), packageSignature)));
        }

        // The host with an empty database, empty folders, the package of the step and the definition that uses it.
        private static async Task<(NodeWebAPIHost NodeWebAPIHost, NpgsqlConnection NpgsqlConnection)> WorkflowHostAsync(ECDsa? eCDsa_Release = null)
        {
            // A fact that writes further definitions while the host runs brings the key they are signed with.
            using ECDsa eCDsa_Own = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            ECDsa eCDsa = eCDsa_Release ?? eCDsa_Own;
            using ECDsa eCDsa_Foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            foreach (string directory in new[] { workflowsDirectory, artifactsDirectory })
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }

            Directory.CreateDirectory(workflowsDirectory);
            WriteWorkflowDefinition("a.json", eCDsa, RouteWorkflow());
            WriteWorkflowDefinition("b.json", eCDsa, RouteWorkflow());
            WriteWorkflowDefinition("foreign.json", eCDsa_Foreign, RouteWorkflow("foreign"));
            WriteWorkflowDefinition("purpose.json", eCDsa, RouteWorkflow("purpose"), SignaturePurpose.Release);
            WriteWorkflowDefinition("unknown.json", eCDsa, RouteWorkflow("unknown", "routes.other"));
            WriteWorkflowDefinition("upload.json", eCDsa, RouteWorkflow("upload", ServerStep.Upload));
            NodeWorkflow serverWorkflow(string name, string binding, NodeWorkflowMap? nodeWorkflowMap) => new(name, "1.0.0", RouteWorkflow().ParametersJson, [new NodeWorkflowStep("result", ServerStep.Result, "1.0.0", [new NodeWorkflowInput("results", binding)], null, nodeWorkflowMap, false)], null);
            WriteWorkflowDefinition("result.json", eCDsa, serverWorkflow("result", "$params.models", null));
            WriteWorkflowDefinition("resultmap.json", eCDsa, serverWorkflow("resultmap", "$item", new NodeWorkflowMap("$params.models", 1)));
            File.WriteAllText(Path.Combine(workflowsDirectory, "broken.json"), "{");

            NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(false, null, [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))]));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "routes.simulate", "1.0.0", null, null, null, null);
            System.Text.Json.Nodes.JsonObject jsonObject = new()
            {
                ["Kind"] = (int)PackageKind.Step,
                ["Limits"] = new PackageLimits(null, 256, null, 1).ToJsonObject(),
                ["Inputs"] = new System.Text.Json.Nodes.JsonArray(new PackagePort("model", NodeArtifactKind.Object, PackagePortCount.One, ["A.B"], null).ToJsonObject()),
                ["Outputs"] = new System.Text.Json.Nodes.JsonArray(new PackagePort("table", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"]).ToJsonObject()),
            };
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET manifest = manifest || '{jsonObject.ToJsonString()}'::jsonb WHERE id = '{packageId}'");

            return (nodeWebAPIHost, npgsqlConnection);
        }

        // Stores a collection of objects as a commit would, with its file.
        private static async Task<string> StoreCollectionAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, params string[] elements)
        {
            byte[] content = Encoding.UTF8.GetBytes("[" + string.Join(" , ", elements) + "]\n");
            string sha256 = ArtifactId(NodeArtifactKind.Object, content);
            string path = Path.Combine(artifactsDirectory, sha256[..2], sha256 + ".gz");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, Gzip(content));
            await ExecuteAsync(npgsqlConnection,
                $"INSERT INTO node.artifact (sha256, kind, type_names, element_count, stored_sha256, stored_bytes, content_bytes) VALUES ('{sha256}', 1, ARRAY['A.B'], {elements.Length}, 'x', 100, {content.Length}); " +
                $"INSERT INTO node.artifact_ref (owner_user_id, sha256, role, expires_at) VALUES ({nodeUser.UserId}, '{sha256}', 1, now() + interval '90 days');");
            return sha256;
        }

        private static async Task<HttpResponseMessage> StartWorkflowAsync(NodeWebAPIHost nodeWebAPIHost, string token, string sha256, Guid? requestId = null, Guid? nodeId = null, string name = "study", string member = "models")
        {
            return await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/workflows", token, new NodeWorkflowCreateRequest(name, "1.0.0", $"{{\"{member}\":\"{sha256}\"}}", nodeId is null ? NodeJobTarget.OwnNodes : NodeJobTarget.Node, nodeId, requestId ?? Guid.NewGuid()));
        }

        /// <summary>
        /// Proves a workflow through the routes: only the definition signed for this purpose with a known package is offered, a start makes one job for each element in the background, each element is a file of its own with its own id, a machine that gives no output fails its job, and that ends the workflow by itself.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserWorkflowsController_StartToEnd()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);

            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/workflows/definitions", token))
            {
                NodeWorkflowDefinitionsResult nodeWorkflowDefinitionsResult = await ReadAsync<NodeWorkflowDefinitionsResult>(httpResponseMessage);
                Assert.Equal([("result", "1.0.0"), ("study", "1.0.0")], nodeWorkflowDefinitionsResult.NodeWorkflows!.Select(x => (x.Name, x.Version)).Order());

                // Neither maps over a server source, so neither has a trial.
                Assert.Empty(nodeWorkflowDefinitionsResult.TrialWorkflows!);
                Assert.Null(nodeWorkflowDefinitionsResult.TrialElementCount);
            }

            // The second element is written with its type last and with spaces; the third is the first one again.
            string[] elements = ["{\"_type\":\"A.B,A\",\"v\":1.50}", "{ \"v\" : \"ż\\u0142\", \"c\": {\"_type\":\"A.C\"}, \"_type\" : \"A.B\" }", "{\"_type\":\"A.B,A\",\"v\":1.50}"];
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, elements);
            Guid requestId = Guid.NewGuid();
            Guid workflowId;
            using (HttpResponseMessage httpResponseMessage = await StartWorkflowAsync(nodeWebAPIHost, token, sha256, requestId, nodeId))
            {
                NodeWorkflowStateResult nodeWorkflowStateResult = await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage);
                Assert.Equal(NodeWorkflowStatus.Running, nodeWorkflowStateResult.Status);
                workflowId = nodeWorkflowStateResult.Id;
            }

            await WaitForAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE workflow_id = '{workflowId}' AND status = 1 AND node_id = '{nodeId}'", "3");
            using (HttpResponseMessage httpResponseMessage = await StartWorkflowAsync(nodeWebAPIHost, token, sha256, requestId, nodeId))
            {
                Assert.Equal(workflowId, (await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage)).Id);
            }

            string[] sha256s = [.. elements.Select(x => ArtifactId(NodeArtifactKind.Object, Encoding.UTF8.GetBytes($"[{x}]")))];
            Assert.Equal(string.Join(",", sha256s), await ScalarAsync(npgsqlConnection, "SELECT string_agg(input_artifacts[1], ',' ORDER BY element_index) FROM node.job"));
            for (int i = 0; i < 2; i++)
            {
                byte[] stored = await File.ReadAllBytesAsync(Path.Combine(artifactsDirectory, sha256s[i][..2], sha256s[i] + ".gz"));
                Assert.Equal($"[{elements[i]}]", Encoding.UTF8.GetString(Unzip(stored)));
                Assert.Equal($"A.B,1,{System.Convert.ToHexStringLower(SHA256.HashData(stored))},{stored.Length}", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', type_names[1], element_count, stored_sha256, stored_bytes) FROM node.artifact WHERE sha256 = '{sha256s[i]}'"));
            }

            Assert.Empty(Directory.GetDirectories(Path.Combine(artifactsDirectory, "uploads")));

            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            await AssertDoneAsync(PostJsonAsync(nodeWebAPIHost, $"node/jobs/{nodeJobClaimResult.JobId}/start", sessionToken, new NodeJobRequest(nodeJobClaimResult.ClaimId)));
            using (HttpResponseMessage httpResponseMessage = await PostTextAsync(nodeWebAPIHost, $"node/jobs/{nodeJobClaimResult.JobId}/complete", sessionToken, $"{{\"ClaimId\":\"{nodeJobClaimResult.ClaimId}\",\"ResultJson\":\"{{}}\"}}"))
            {
                NodeJobStateResult nodeJobStateResult = await ReadAsync<NodeJobStateResult>(httpResponseMessage);
                Assert.Equal((NodeJobStatus.Failed, NodeJobReason.OutputMismatch), (nodeJobStateResult.Status, nodeJobStateResult.Reason));
            }

            await WaitForAsync(npgsqlConnection, $"SELECT concat_ws(',', status, reason) FROM node.workflow WHERE id = '{workflowId}'", $"11,{(int)NodeJobReason.StepFailed}");
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/workflows/{workflowId}", token))
            {
                NodeWorkflowStepResult nodeWorkflowStepResult = Assert.Single((await ReadAsync<NodeWorkflowDetailsResult>(httpResponseMessage)).Steps!);
                Assert.Equal((NodeWorkflowStepStatus.Failed, 3, 3), (nodeWorkflowStepResult.Status, nodeWorkflowStepResult.TotalCount, nodeWorkflowStepResult.FailedCount));
                Assert.Contains("'table'", nodeWorkflowStepResult.Failures![0].Message, StringComparison.Ordinal);
            }

            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/workflows/{workflowId}/cancel", token));
        }

        /// <summary>
        /// Proves what a start is refused for, that another account finds neither the artifact nor the workflow, and the cancellation.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserWorkflowsController_RefusalsAndCancel()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Other = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}", "{\"_type\":\"A.B\",\"v\":1}");
            const string route = "node/user/workflows";

            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, StartWorkflowAsync(nodeWebAPIHost, token_Other, sha256));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, StartWorkflowAsync(nodeWebAPIHost, token, sha256, name: "foreign"));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, StartWorkflowAsync(nodeWebAPIHost, token, sha256, nodeId: Guid.NewGuid()));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, StartWorkflowAsync(nodeWebAPIHost, token, sha256, member: "other"));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, StartWorkflowAsync(nodeWebAPIHost, token, "no id"));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, token));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}?state=99", token));

            TestNodeArtifactDisk testNodeArtifactDisk = (TestNodeArtifactDisk)nodeWebAPIHost.Services.GetRequiredService<NodeArtifactDisk>();
            testNodeArtifactDisk.FreeGigabytes = 40;
            await AssertRefusedAsync(HttpStatusCode.ServiceUnavailable, NodeErrorCode.StorageFull, StartWorkflowAsync(nodeWebAPIHost, token, sha256));
            Assert.Equal(NodeStorageState.Limited, nodeWebAPIHost.ServiceState.StorageState);
            testNodeArtifactDisk.FreeGigabytes = 400;

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact SET element_count = 2001 WHERE sha256 = '{sha256}'");
            using (HttpResponseMessage httpResponseMessage = await StartWorkflowAsync(nodeWebAPIHost, token, sha256))
            {
                string text = await httpResponseMessage.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage.StatusCode);
                Assert.Contains(NodeErrorCode.FanOutLimitExceeded, text, StringComparison.Ordinal);
                Assert.Contains("2001 jobs, and 2000 are allowed", text, StringComparison.Ordinal);
            }

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact SET element_count = 2, stored_bytes = {20 * Limit.GigabyteBytes} WHERE sha256 = '{sha256}'");
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.QuotaExceeded, StartWorkflowAsync(nodeWebAPIHost, token, sha256));
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact SET stored_bytes = 100 WHERE sha256 = '{sha256}'");
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.workflow"));

            Guid requestId = Guid.NewGuid();
            using HttpResponseMessage httpResponseMessage_Start = await StartWorkflowAsync(nodeWebAPIHost, token, sha256, requestId);
            Guid workflowId = (await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage_Start)).Id;
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, StartWorkflowAsync(nodeWebAPIHost, token, new string('a', 64), requestId));
            await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.job WHERE status = 1", "2");

            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}/{workflowId}", token_Other));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/{workflowId}/cancel", token_Other));
            for (int i = 0; i < 2; i++)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"{route}/{workflowId}/cancel", token);
                Assert.Equal(NodeWorkflowStatus.Canceled, (await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage)).Status);
            }

            Assert.Equal("2", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.job WHERE status = 12"));
            using HttpResponseMessage httpResponseMessage_List = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}?state={(int)NodeWorkflowStatus.Canceled}", token);
            Assert.Equal(workflowId, Assert.Single((await ReadAsync<NodeWorkflowsResult>(httpResponseMessage_List)).NodeWorkflows!).Id);
        }

        /// <summary>
        /// Proves that the timer brings a workflow forward whose signal was lost, and that a collection whose file is gone or damaged ends its workflow instead of holding it up.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeWorkflow_TimerAndLostFile()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string sha256_Whole = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}", "{\"_type\":\"A.B\",\"v\":1}");
            string sha256_Gone = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\",\"v\":2}", "{\"_type\":\"A.B\",\"v\":3}");
            string sha256_Damaged = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\",\"v\":4}", "{\"_type\":\"A.B\",\"v\":5}");
            File.Delete(Path.Combine(artifactsDirectory, sha256_Gone[..2], sha256_Gone + ".gz"));
            await File.WriteAllBytesAsync(Path.Combine(artifactsDirectory, sha256_Damaged[..2], sha256_Damaged + ".gz"), [1, 2, 3]);

            // Straight into the database, so nothing signals.
            string packageSha256 = (await ScalarAsync(npgsqlConnection, "SELECT sha256 FROM node.package"))!;
            foreach (string sha256 in new[] { sha256_Gone, sha256_Damaged, sha256_Whole })
            {
                NodeWorkflowRun nodeWorkflowRun = new(Guid.NewGuid(), nodeUser, null, RouteWorkflow(), sha256, $"{{\"models\":\"{sha256}\"}}", NodeJobTarget.OwnNodes, null, NodeJobCreator.User, new Dictionary<string, string>() { ["simulate"] = packageSha256 });
                Assert.NotNull((await nodeWebAPIHost.Converter.InsertNodeWorkflowAsync(nodeWorkflowRun, 0)).WorkflowId);
            }

            nodeWebAPIHost.ServiceState.StorageState = NodeStorageState.Undefined;
            Assert.True(await nodeWebAPIHost.Converter.RunNodeSweepAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.SweepState, nodeWebAPIHost.HeartbeatSignal, nodeWebAPIHost.Services.GetRequiredService<DiGi.Node.Interfaces.INodeMailSender>(), nodeWebAPIHost.UserDirectory, TimeProvider.System, nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>(), nodeWebAPIHost.Services.GetRequiredService<NodeArtifactDisk>(), CancellationToken.None));

            Assert.Equal(NodeStorageState.Available, nodeWebAPIHost.ServiceState.StorageState);
            Assert.Equal($"{sha256_Whole},3,0", await ScalarAsync(npgsqlConnection, "SELECT concat_ws(',', definition_hash, status, reason) FROM node.workflow WHERE status = 3"));
            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.workflow WHERE status = 11 AND reason = {(int)NodeJobReason.ArtifactMissing}"));
            Assert.Equal("2", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.job"));
        }

        /// <summary>
        /// Proves that the timer tells once about a workflow no machine can go on with, that the feed names the workflow, and that the time starts anew when a machine that could take its jobs is there.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeWorkflow_StuckEvent()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}", "{\"_type\":\"A.B\",\"v\":1}");
            Guid workflowId;
            using (HttpResponseMessage httpResponseMessage = await StartWorkflowAsync(nodeWebAPIHost, token, sha256))
            {
                workflowId = (await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage)).Id;
            }

            await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.job WHERE status = 1", "2");

            async Task SweepAsync() => Assert.True(await nodeWebAPIHost.Converter.RunNodeSweepAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.SweepState, nodeWebAPIHost.HeartbeatSignal, nodeWebAPIHost.Services.GetRequiredService<DiGi.Node.Interfaces.INodeMailSender>(), nodeWebAPIHost.UserDirectory, TimeProvider.System, nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>()));

            await SweepAsync();
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.workflow WHERE stuck_since IS NOT NULL"));
            await ExecuteAsync(npgsqlConnection, "UPDATE node.workflow SET stuck_since = stuck_since - interval '10 minutes'");
            await SweepAsync();
            await SweepAsync();

            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/events", token))
            {
                List<NodeEvent> nodeEvents = (await ReadAsync<NodeEventsResult>(httpResponseMessage)).NodeEvents!;
                Assert.Equal([(NodeEventType.WorkflowStuck, workflowId), (NodeEventType.WorkflowStarted, workflowId)], nodeEvents.Select(x => (x.Type, x.WorkflowId!.Value)));
            }

            await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            await SweepAsync();
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.workflow WHERE stuck_since IS NOT NULL"));
        }
    }
}
