using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves that the buildings of a job's input are read from a tile as the server stores it (DiGi.Node#24).
        /// </summary>
        [Fact]
        public async Task NodeMapInputKeys()
        {
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(7, [new BuildingSolarRadiationTileBuilding("a", null, null, null), new BuildingSolarRadiationTileBuilding("b", null, null, null)], null);
            byte[] content = Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String(buildingSolarRadiationTile)!);
            string directory = Path.Combine(Path.GetTempPath(), "digi-node-map-" + Guid.NewGuid().ToString("N"));
            string sha256 = System.Convert.ToHexStringLower(SHA256.HashData(content));
            try
            {
                Directory.CreateDirectory(Path.Combine(directory, sha256[..2]));
                await File.WriteAllBytesAsync(Path.Combine(directory, sha256[..2], sha256 + ".gz"), Gzip(content));

                HashSet<(int CountyId, string Reference)>? keys = await DiGi.Node.WebAPI.Query.NodeMapInputKeysAsync(directory, [sha256]);
                Assert.NotNull(keys);
                Assert.Equal([(7, "a"), (7, "b")], keys.Order());
                Assert.Null(await DiGi.Node.WebAPI.Query.NodeMapInputKeysAsync(directory, [new string('a', 64)]));
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }
        }

        /// <summary>
        /// Proves the map values of a workflow through the routes (DiGi.Node#24): a map file is read strictly when its job finishes, a repeated question answers only the tiles finished since, a late result is told again, a reused one is on the map of the next run, and another account and a token get nothing.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserWorkflowsController_Map()
        {
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            foreach (string directory in new[] { workflowsDirectory, artifactsDirectory })
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }

            Directory.CreateDirectory(workflowsDirectory);
            WriteWorkflowDefinition("maps.json", eCDsa, new NodeWorkflow("maps", "1.0.0", """{"type":"object","properties":{"tiles":{"type":"string"}},"required":["tiles"]}""", [new NodeWorkflowStep("solve", "maps.solve", "1.0.0", [new NodeWorkflowInput("tile", "$item")], null, new NodeWorkflowMap("$params.tiles", 1), false)], [new NodeWorkflowFailurePolicy("solve", null, 100)]));

            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(false, null, [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))]));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "maps.solve", "1.0.0", null, null, null, null);
            System.Text.Json.Nodes.JsonObject jsonObject = new()
            {
                ["Kind"] = (int)PackageKind.Step,
                ["Limits"] = new PackageLimits(null, 256, null, 1).ToJsonObject(),
                ["Execution"] = new PackageExecution(true, true, 3, false).ToJsonObject(),
                ["Inputs"] = new System.Text.Json.Nodes.JsonArray(new PackagePort("tile", NodeArtifactKind.Object, PackagePortCount.One, ["A.B"], null).ToJsonObject()),
                ["Outputs"] = new System.Text.Json.Nodes.JsonArray(new PackagePort("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"]).ToJsonObject()),
                ["Map"] = new PackageMap("map", [new PackageMapValue("irradiation", "Solar radiation", "kWh/m²", PackageMapScale.Sequential), new PackageMapValue("change", "Change", null, PackageMapScale.Diverging)]).ToJsonObject(),
            };
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET manifest = manifest || '{jsonObject.ToJsonString()}'::jsonb WHERE id = '{packageId}'");

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            static string Tile(int countyId, params string[] references) => $"{{\"_type\":\"A.B,A\",\"CountyId\":{countyId},\"Buildings\":[{string.Join(",", references.Select(x => $"{{\"Reference\":\"{x}\"}}"))}]}}";
            string sha256_Tiles = await StoreCollectionAsync(npgsqlConnection, nodeUser, Tile(1, "a", "b"), Tile(2, "a", "c"), Tile(1, "d"), Tile(1, "e", "f"));

            async Task<Guid> StartAsync()
            {
                using HttpResponseMessage httpResponseMessage = await StartWorkflowAsync(nodeWebAPIHost, token, sha256_Tiles, nodeId: nodeId, name: "maps", member: "tiles");
                return (await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage)).Id;
            }

            Guid workflowId = await StartAsync();
            await WaitForAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE workflow_id = '{workflowId}' AND status = 1", "4");

            // The jobs are claimed in the order of the tiles.
            await ExecuteAsync(npgsqlConnection, "UPDATE node.job SET created_at = created_at + element_index * interval '1 second'");

            async Task<NodeMapResult> MapAsync(Guid id, long after = 0, string? value = null)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/workflows/{id}/map?after={after}{(value is null ? null : "&value=" + value)}", token);
                return await ReadAsync<NodeMapResult>(httpResponseMessage);
            }

            static IEnumerable<(NodeJobStatus, int, string, double?)> Rows(NodeMapResult nodeMapResult) => nodeMapResult.Tiles!.SelectMany(x => x.Rows!.Select(y => (x.Status, y.CountyId, y.Reference!, y.Value)));

            async Task<(NodeJobClaimResult NodeJobClaimResult, string Sha256)> UploadAsync(string text)
            {
                NodeJobClaimResult result = await ClaimAsync(nodeWebAPIHost, sessionToken);
                await AssertDoneAsync(PostJsonAsync(nodeWebAPIHost, $"node/jobs/{result.JobId}/start", sessionToken, new NodeJobRequest(result.ClaimId)));
                string route = $"node/jobs/{result.JobId}/artifacts";
                byte[] content = Encoding.UTF8.GetBytes(text);
                string sha256 = ArtifactId(NodeArtifactKind.File, content);
                Guid uploadId = await StartFileAsync(nodeWebAPIHost, route, result.JobToken!, sha256, "map.csv", "map");
                await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, result.JobToken!, uploadId, "1", Gzip(content)));
                await AssertDoneAsync(CommitAsync(nodeWebAPIHost, route, result.JobToken!, uploadId));
                return (result, sha256);
            }

            async Task<(NodeJobStatus, NodeJobReason)> CompleteAsync(NodeJobClaimResult nodeJobClaimResult)
            {
                using HttpResponseMessage httpResponseMessage = await PostTextAsync(nodeWebAPIHost, $"node/jobs/{nodeJobClaimResult.JobId}/complete", sessionToken, $"{{\"ClaimId\":\"{nodeJobClaimResult.ClaimId}\",\"ResultJson\":\"{{}}\"}}");
                NodeJobStateResult nodeJobStateResult = await ReadAsync<NodeJobStateResult>(httpResponseMessage);
                return (nodeJobStateResult.Status, nodeJobStateResult.Reason);
            }

            async Task<string?> ErrorAsync(Guid jobId) => await ScalarAsync(npgsqlConnection, $"SELECT error_message FROM node.job WHERE id = '{jobId}'");

            const string header = "countyId,reference,irradiation,change\n";

            // The values are known before the first tile finishes.
            NodeMapResult nodeMapResult = await MapAsync(workflowId);
            Assert.Equal(["irradiation", "change"], nodeMapResult.Values!.Select(x => x.Column));
            Assert.Equal(("irradiation", NodeMapCheck.NotChecked, 0L, false), (nodeMapResult.Value, nodeMapResult.Check, nodeMapResult.After, nodeMapResult.HasMore));
            Assert.Empty(nodeMapResult.Tiles!);

            (NodeJobClaimResult nodeJobClaimResult_1, _) = await UploadAsync(header + "1,a,10.5,1\n1,b,20,2\n");
            Assert.Equal((NodeJobStatus.Succeeded, NodeJobReason.Undefined), await CompleteAsync(nodeJobClaimResult_1));
            nodeMapResult = await MapAsync(workflowId);
            Assert.Equal([(NodeJobStatus.Succeeded, 1, "a", (double?)10.5), (NodeJobStatus.Succeeded, 1, "b", 20)], Rows(nodeMapResult));
            long after = nodeMapResult.After;
            Assert.True(after > 0);
            Assert.Empty((await MapAsync(workflowId, after)).Tiles!);
            Assert.Equal(after, (await MapAsync(workflowId, after)).After);

            // A result that comes after its job expired is told again.
            (NodeJobClaimResult nodeJobClaimResult_2, _) = await UploadAsync(header + "2,a,30,3\n");
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)NodeJobStatus.Expired}, finished_at = now() WHERE id = '{nodeJobClaimResult_2.JobId}'");
            nodeMapResult = await MapAsync(workflowId, after);
            Assert.Equal([(NodeJobStatus.Expired, 2, "a", (double?)null), (NodeJobStatus.Expired, 2, "c", null)], Rows(nodeMapResult));
            after = nodeMapResult.After;
            Assert.Equal((NodeJobStatus.Succeeded, NodeJobReason.Undefined), await CompleteAsync(nodeJobClaimResult_2));
            nodeMapResult = await MapAsync(workflowId, after, "change");
            Assert.Equal([(NodeJobStatus.Succeeded, 2, "a", (double?)3)], Rows(nodeMapResult));
            after = nodeMapResult.After;

            // A building of another tile: the output is refused, and the tile is on the map as failed.
            (NodeJobClaimResult nodeJobClaimResult_3, _) = await UploadAsync(header + "1,a,1,1\n");
            Assert.Equal((NodeJobStatus.Failed, NodeJobReason.OutputMismatch), await CompleteAsync(nodeJobClaimResult_3));
            Assert.Contains("not in the job's input", await ErrorAsync(nodeJobClaimResult_3.JobId), StringComparison.Ordinal);
            nodeMapResult = await MapAsync(workflowId, after);
            Assert.Equal([(NodeJobStatus.Failed, 1, "d", (double?)null)], Rows(nodeMapResult));
            after = nodeMapResult.After;

            // The rows of all map files of the workflow are limited together.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET map_rows = {Limit.MapRows - 2} WHERE id = '{nodeJobClaimResult_1.JobId}'");
            (NodeJobClaimResult nodeJobClaimResult_4, _) = await UploadAsync(header + "1,e,1,1\n1,f,1,1\n");
            Assert.Equal((NodeJobStatus.Failed, NodeJobReason.OutputMismatch), await CompleteAsync(nodeJobClaimResult_4));
            Assert.Contains("1000000 rows", await ErrorAsync(nodeJobClaimResult_4.JobId), StringComparison.Ordinal);
            await WaitForAsync(npgsqlConnection, $"SELECT (status >= 10)::text FROM node.workflow WHERE id = '{workflowId}'", "true");

            // One answer holds a bounded number of tiles.
            NodeMapJobs nodeMapJobs = (await nodeWebAPIHost.Converter.NodeMapJobsAsync(workflowId, nodeUser.UserId, 0, 3))!;
            Assert.Equal((3, true), (nodeMapJobs.Jobs.Count, nodeMapJobs.HasMore));
            NodeMapJobs nodeMapJobs_Rest = (await nodeWebAPIHost.Converter.NodeMapJobsAsync(workflowId, nodeUser.UserId, nodeMapJobs.After, 3))!;
            Assert.Equal((1, false), (nodeMapJobs_Rest.Jobs.Count, nodeMapJobs_Rest.HasMore));

            // What the server's check said holds for every value, and the values stay readable.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.workflow SET reason = {(int)NodeJobReason.ResultMismatch} WHERE id = '{workflowId}'");
            nodeMapResult = await MapAsync(workflowId);
            Assert.Equal((NodeMapCheck.Rejected, 4), (nodeMapResult.Check, nodeMapResult.Tiles!.Count));
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.workflow SET reason = 0 WHERE id = '{workflowId}'; UPDATE node.workflow_step SET report = '{{\"KeptPrivateReason\":\"SolverVersion\"}}' WHERE workflow_id = '{workflowId}'");
            Assert.Equal(NodeMapCheck.NotChecked, (await MapAsync(workflowId)).Check);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.workflow_step SET report = '{{\"StoredCount\":1}}' WHERE workflow_id = '{workflowId}'");
            Assert.Equal(NodeMapCheck.Accepted, (await MapAsync(workflowId)).Check);

            // The next run takes the two good results over, and they are on its map.
            Guid workflowId_Next = await StartAsync();
            await WaitForAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE workflow_id = '{workflowId_Next}'", "4");
            nodeMapResult = await MapAsync(workflowId_Next);
            Assert.Equal([(NodeJobStatus.Succeeded, 1, "a", (double?)10.5), (NodeJobStatus.Succeeded, 1, "b", 20), (NodeJobStatus.Succeeded, 2, "a", 30)], Rows(nodeMapResult).Order());

            // The check of the server rejects that run. It held copies, so the results they came from are not taken over again either.
            async Task<string?> ReusedCountAsync(Guid id)
            {
                await WaitForAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE workflow_id = '{id}'", "4");
                string? result = await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE workflow_id = '{id}' AND reused_at IS NOT NULL");
                await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)NodeJobStatus.Canceled}, finished_at = now() WHERE workflow_id = '{id}' AND status = {(int)NodeJobStatus.Queued}; UPDATE node.workflow SET status = {(int)NodeWorkflowStatus.Failed}, finished_at = now() WHERE id = '{id}'");
                return result;
            }

            Assert.Equal("2", await ReusedCountAsync(workflowId_Next));
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.workflow SET reason = {(int)NodeJobReason.ResultMismatch} WHERE id = '{workflowId_Next}'");
            Assert.Equal("0", await ReusedCountAsync(await StartAsync()));

            // What was computed after the rejection is a new result and is taken over.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.workflow SET finished_at = now() - interval '1 day' WHERE id = '{workflowId_Next}'");
            Assert.Equal("2", await ReusedCountAsync(await StartAsync()));

            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/workflows/{workflowId}/map?value=other", token));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/workflows/{workflowId}/map", SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser())));
            await AssertRefusedAsync(HttpStatusCode.Unauthorized, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/workflows/{workflowId}/map", nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead)));
        }
    }
}
