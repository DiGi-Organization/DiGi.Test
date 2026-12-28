using DiGi.EPW.Classes;
using DiGi.GIS.Classes;
using DiGi.GIS.PostgreSQL;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.WebAPI.Classes;
using DiGi.Node.WebAPI.Enums;
using DiGi.PostgreSQL.Classes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        private static SurfaceSolarRadiation SolarSurface(string reference, double irradiation = 100, double skyVisibility = 0.5, byte shadingFactor = 128, int hourCount = 8760)
        {
            byte[] shadingFactors = new byte[hourCount];
            Array.Fill(shadingFactors, shadingFactor);
            return new SurfaceSolarRadiation(reference, 10, new Geometry.Spatial.Classes.Vector3D(0, 0, 1), skyVisibility, 0.5, irradiation, irradiation, 0, 0, irradiation, irradiation * 10, shadingFactors);
        }

        private static BuildingSolarRadiationResult SolarResult(IEnumerable<SurfaceSolarRadiation> surfaceSolarRadiations)
        {
            return new BuildingSolarRadiationResult("R", 1, 1, 0, 1, GIS.Enums.WeatherSourceType.EPW, "1", null, null, null, null, surfaceSolarRadiations);
        }

        /// <summary>
        /// Verifies the size of the sample of a machine (07 §6): 2 % of its buildings, at least 5, and all of them when there are fewer, or what the operator set (24 §2).
        /// </summary>
        [Fact]
        public void NodeSolarSampleCount_Bounds()
        {
            Assert.Equal([0, 3, 5, 5, 5, 6, 20], new[] { 0, 3, 5, 6, 250, 251, 1000 }.Select(x => Query.NodeSolarSampleCount(x)));

            static NodeSettingResult Setting(string key, long value) => new(new JsonObject() { [nameof(NodeSettingResult.Key)] = key, [nameof(NodeSettingResult.Value)] = value });
            List<NodeSettingResult> nodeSettingResults = [Setting("results.spotCheckPercent", 10), Setting("results.spotCheckMinimum", 20)];
            Assert.Equal([0, 3, 20, 20, 21, 100], new[] { 0, 3, 100, 200, 201, 1000 }.Select(x => Query.NodeSolarSampleCount(x, nodeSettingResults)));
            Assert.Equal(1000, Query.NodeSolarSampleCount(1000, [Setting("results.spotCheckPercent", 100)]));
        }

        /// <summary>
        /// Verifies the two limits of each quantity (07 §6.2): a difference just inside passes and one just outside is a disagreement, one step of a shading factor alone passes and two do not, many single steps are a disagreement, and a missing surface or hour is one.
        /// </summary>
        [Fact]
        public void CompareNodeSolarResults_Limits()
        {
            NodeSolarTolerances? nodeSolarTolerances = Query.NodeSolarTolerances(1);
            Assert.NotNull(nodeSolarTolerances);
            Assert.Null(Query.NodeSolarTolerances(2));

            SurfaceSolarRadiation[] server = [.. Enumerable.Range(0, 5).Select(x => SolarSurface("S" + x))];
            bool IsDisagreement(params SurfaceSolarRadiation[] node)
            {
                NodeSolarComparison nodeSolarComparison = new();
                nodeSolarComparison.CompareNodeSolarResults(SolarResult(node), SolarResult(server), nodeSolarTolerances);
                return nodeSolarComparison.IsNodeSolarDisagreement(nodeSolarTolerances);
            }

            SurfaceSolarRadiation[] With(SurfaceSolarRadiation surfaceSolarRadiation) => [surfaceSolarRadiation, .. server.Skip(1)];

            Assert.False(IsDisagreement(server));

            // Relative 0.0001 % for 99 % of the values: one of the 40 compared is already more than 1 % of them.
            Assert.False(IsDisagreement(With(SolarSurface("S0", irradiation: 100 * (1 + 5e-7)))));
            Assert.True(IsDisagreement(With(SolarSurface("S0", irradiation: 100 * (1 + 5e-6)))));
            Assert.True(IsDisagreement(With(SolarSurface("S0", irradiation: 100.2))));

            Assert.False(IsDisagreement(With(SolarSurface("S0", skyVisibility: 0.5 + 5e-10))));
            Assert.True(IsDisagreement(With(SolarSurface("S0", skyVisibility: 0.5 + 2e-6))));

            // Every hour of one surface of five is one step off: 20 % of the factors.
            Assert.True(IsDisagreement(With(SolarSurface("S0", shadingFactor: 129))));
            SurfaceSolarRadiation OneHour(byte value)
            {
                byte[] shadingFactors = (byte[])server[0].ShadingFactors!.Clone();
                shadingFactors[7] = value;
                return new SurfaceSolarRadiation("S0", 10, server[0].Normal, 0.5, 0.5, 100, 100, 0, 0, 100, 1000, shadingFactors);
            }

            Assert.False(IsDisagreement(With(OneHour(129))));
            Assert.True(IsDisagreement(With(OneHour(130))));

            Assert.True(IsDisagreement([.. server.Skip(1)]));
            Assert.True(IsDisagreement(With(SolarSurface("S9"))));
            Assert.True(IsDisagreement(With(SolarSurface("S0", hourCount: 8759))));

            NodeSolarComparison nodeSolarComparison_Missing = new();
            nodeSolarComparison_Missing.CompareNodeSolarResults(SolarResult(server), null, nodeSolarTolerances);
            Assert.True(nodeSolarComparison_Missing.IsNodeSolarDisagreement(nodeSolarTolerances));
            Assert.Equal(NodeSolarQuantity.SurfaceSet, Assert.Single(nodeSolarComparison_Missing.Differences).Quantity);

            Assert.True(SolarSurface("S0").IsNodeSolarSurfaceValid());
            Assert.False(SolarSurface("S0", skyVisibility: 1.1).IsNodeSolarSurfaceValid());
            Assert.False(SolarSurface("S0", skyVisibility: double.NaN).IsNodeSolarSurfaceValid());
            Assert.False(SolarSurface("S0", irradiation: -1).IsNodeSolarSurfaceValid());
            Assert.False(SolarSurface("S0", irradiation: double.PositiveInfinity).IsNodeSolarSurfaceValid());
            Assert.False(SolarSurface("S0", hourCount: 24).IsNodeSolarSurfaceValid());
        }

        /// <summary>
        /// Proves the storing step on the test databases (DiGi.Node#15, D38, D99, D102, D128): the results of a machine over tiles of the server are solved again and stored with the account and the input hashes; an account without the switch stores nothing and is told; another solver version is kept private without a mark; a tile that no server step made and impossible values are refused; a wrong value stores nothing, marks the machine once and collects the evidence. Only what is stored ends the kept comparisons of the overview, and only those of its county part (25 §4.3).
        /// <para>Long test (80 s): runs when DIGI_TEST_MAX_DURATION is Long.</para>
        /// </summary>
        [LongSkippableFact]
        public async Task NodeGISStoreSolarRadiationServerStep_Batch()
        {
            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = GISTestConnectionDatas();
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            try
            {
                GISScratch gISScratch_Stored = await SeedGISScratchAsync(connectionData_Main, connectionData_Storage);
                Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Solver", eCDsa);
                const string parametersJson = "\"radii\":[0,50]";
                NodeServerStepContext Context_Source() => new(nodeUser.UserId, Guid.NewGuid(), $"{{\"countyIds\":[{gISScratch_Stored.CountyId_A}],{parametersJson}}}", new Dictionary<string, List<string>>());

                string sha256_Weather = Assert.Single((await WeatherStep(nodeWebAPIHost, gISScratch_Stored).ExecuteAsync(Context_Source(), CancellationToken.None)).Outputs!["weather"]);
                List<string> sha256s_Tile = (await TilesStep(nodeWebAPIHost, gISScratch_Stored).ExecuteAsync(Context_Source(), CancellationToken.None)).Outputs!["tiles"];
                EPWFile ePWFile = ReadArtifact<EPWFile>(sha256_Weather);
                List<BuildingSolarRadiationTile> buildingSolarRadiationTiles = [.. sha256s_Tile.Select(ReadArtifact<BuildingSolarRadiationTile>)];
                List<BuildingSolarRadiationTileResult> buildingSolarRadiationTileResults = [.. buildingSolarRadiationTiles.Select(x => x.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0, 50] })!)];
                Assert.Equal(6, buildingSolarRadiationTileResults.Sum(x => x.BuildingSolarRadiationResults!.Count));

                Guid packageId = Guid.NewGuid();
                Guid packageId_Other = Guid.NewGuid();
                foreach ((Guid id, int solverVersion) in new[] { (packageId, 1), (packageId_Other, 2) })
                {
                    await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.package (id, sha256, name, version, trust, manifest, runtime_api, min_threads, preferred_threads, processes, memory_limit_mib, idempotent, max_attempts, signature, signature_algorithm, created_by) VALUES ('{id}', '{id:N}', 'solve.{id:N}', '1.0.0', 1, '{{\"Kind\": 1, \"SolverVersion\": {solverVersion}}}', 1, 1, 1, 1, 100, true, 3, '\\x00', 1, 3);");
                }

                await using NpgsqlConnection npgsqlConnection_Storage = await OpenGISAsync(connectionData_Storage);
                Assert.True(await npgsqlConnection_Storage.TableAsync_BuildingSolarRadiation());
                NodeStoreSolarRadiationServerStep nodeStoreSolarRadiationServerStep = new(nodeWebAPIHost.Converter, nodeWebAPIHost.ServiceState, new BuildingSolarRadiationPostgreSQLConverter(connectionData_Storage), nodeWebAPIHost.UserDirectory, nodeWebAPIHost.Services.GetRequiredService<NodeResultOverviewCache>());

                // The comparisons an overview kept before, of the county part the step writes and of another one.
                NodeResultOverviewCache nodeResultOverviewCache = nodeWebAPIHost.Services.GetRequiredService<NodeResultOverviewCache>();
                void Keep(int countyId) => Assert.True(nodeResultOverviewCache.Set(countyId, $"{countyId}", [], nodeResultOverviewCache.StoreCount(countyId)));
                bool IsKept(int countyId) => nodeResultOverviewCache.TryGet($"{countyId}", out _, out _);
                Keep(gISScratch_Stored.CountyId_A);
                Keep(gISScratch_Stored.CountyId_B);

                // A workflow whose solve jobs a machine finished with the given results.
                async Task<(NodeServerStepContext Context, Guid WorkflowId)> SolvedAsync(Func<BuildingSolarRadiationTileResult, BuildingSolarRadiationTileResult>? func = null, Guid? packageId_Job = null, bool isServerTile = true)
                {
                    NodeWorkflow nodeWorkflow = new("fact", "1.0.0", null, [new NodeWorkflowStep("tiles", ServerStep.GISBuildingTiles, "1.0.0", null, null, null, false)], null);
                    NodeWorkflowRun nodeWorkflowRun = new(Guid.NewGuid(), nodeUser, null, nodeWorkflow, "hash", "{}", NodeJobTarget.OwnNodes, null, NodeJobCreator.User, new Dictionary<string, string>() { ["tiles"] = $"{ServerStep.GISBuildingTiles}@1.0.0" });
                    // The workflows before this one are over: an account has a limit of active ones.
                    await ExecuteAsync(npgsqlConnection, $"UPDATE node.workflow SET status = {(int)NodeWorkflowStatus.Succeeded} WHERE owner_user_id = {nodeUser.UserId};");
                    Guid workflowId = (await nodeWebAPIHost.Converter.InsertNodeWorkflowAsync(nodeWorkflowRun, 0)).WorkflowId!.Value;
                    string tiles = string.Join(",", sha256s_Tile.Select(x => $"\"{x}\""));
                    await ExecuteAsync(npgsqlConnection, $"UPDATE node.workflow_step SET status = 10, outputs = '{{\"tiles\":[{(isServerTile ? tiles : string.Empty)}]}}' WHERE workflow_id = '{workflowId}' AND step_id = 'tiles';");
                    await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.workflow_step (workflow_id, step_id, package_hash, status, outputs) VALUES ('{workflowId}', 'weather', '{ServerStep.GISEPW}@1.0.0', 10, '{{\"weather\":[\"{sha256_Weather}\"]}}');");

                    NodeServerStepContext context_Store = new(nodeUser.UserId, workflowId, "{}", new Dictionary<string, List<string>>());
                    List<string> typeNames = [.. Query.ServerUploadTypeNames(), typeof(BuildingSolarRadiationTileResult).FullName!, typeof(BuildingSolarRadiationResult).FullName!, typeof(SurfaceSolarRadiation).FullName!];
                    List<string> sha256s = [];
                    for (int i = 0; i < buildingSolarRadiationTileResults.Count; i++)
                    {
                        BuildingSolarRadiationTileResult buildingSolarRadiationTileResult = func is null ? buildingSolarRadiationTileResults[i] : func(buildingSolarRadiationTileResults[i]);
                        (string? sha256, NodeJobReason nodeJobReason) = await nodeWebAPIHost.Converter.StoreNodeArtifactAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.Services.GetRequiredService<NodeArtifactDisk>(), context_Store, buildingSolarRadiationTileResult, typeNames);
                        Assert.Equal(NodeJobReason.Undefined, nodeJobReason);
                        sha256s.Add(sha256!);
                        string input = new NodeStepRequest($"{{{parametersJson}}}", []).ToJsonObject()!.ToJsonString();
                        await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.job (id, user_id, email, package_id, target, created_by, input, status, claimed_node_id, workflow_id, step_id, input_artifacts, output_artifacts, finished_at) VALUES (gen_random_uuid(), {nodeUser.UserId}, '{nodeUser.Email}', '{packageId_Job ?? packageId}', 2, 1, '{input}', 10, '{nodeId}', '{workflowId}', 'solve', '{{{sha256s_Tile[i]},{sha256_Weather}}}', '{{{sha256}}}', now());");
                    }

                    return (new NodeServerStepContext(nodeUser.UserId, workflowId, "{}", new Dictionary<string, List<string>>() { ["results"] = sha256s }), workflowId);
                }

                string text_Count = $"SELECT count(*) FROM building_solar_radiation WHERE county_id = {gISScratch_Stored.CountyId_A}";
                static (long, long, string?) Summary(NodeServerStepResult x) => (x.Report!.StoredCount, x.Report.RefusedCount, x.Report.KeptPrivateReason);
                Task<string?> EventCountAsync(Guid workflowId, NodeEventType nodeEventType) => ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE workflow_id = '{workflowId}' AND type = {(int)nodeEventType}");

                // A trial of an account that may write shared data leaves the shared table unchanged (25 §3.3).
                (NodeServerStepContext context, Guid workflowId) = await SolvedAsync();
                NodeServerStepResult nodeServerStepResult_Trial = await nodeStoreSolarRadiationServerStep.ExecuteAsync(new NodeServerStepContext(context.UserId, context.WorkflowId, context.ParametersJson, context.Inputs, true), CancellationToken.None);
                Assert.Equal((0L, 0L, "Trial"), Summary(nodeServerStepResult_Trial));
                Assert.Equal(context.Inputs["results"], nodeServerStepResult_Trial.Outputs!["results"]);
                Assert.Equal("0", await ScalarAsync(npgsqlConnection_Storage, text_Count));
                Assert.True(IsKept(gISScratch_Stored.CountyId_A));

                // An account without the switch: the results stay its own output.
                (context, workflowId) = await SolvedAsync();
                nodeWebAPIHost.UserDirectory.UserIds_WithoutSharedData.Add(nodeUser.UserId);
                NodeServerStepResult nodeServerStepResult = await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None);
                Assert.Equal(context.Inputs["results"], nodeServerStepResult.Outputs!["results"]);
                Assert.Equal((0, 0, "SharedDataWriter"), Summary(nodeServerStepResult));
                Assert.Equal("0", await ScalarAsync(npgsqlConnection_Storage, text_Count));
                Assert.Equal("1", await EventCountAsync(workflowId, NodeEventType.ResultsKeptPrivate));
                nodeWebAPIHost.UserDirectory.UserIds_WithoutSharedData.Clear();

                // Another solver version: neither checked nor stored, and no mark.
                (context, workflowId) = await SolvedAsync(packageId_Job: packageId_Other);
                Assert.Equal((0, 0, "SolverVersion"), Summary(await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None)));
                Assert.Equal("0", await ScalarAsync(npgsqlConnection_Storage, text_Count));
                Assert.Equal("1", await EventCountAsync(workflowId, NodeEventType.ResultsKeptPrivate));

                // A tile that no step of the server made is no basis for a check, so nothing of it is stored.
                (context, _) = await SolvedAsync(isServerTile: false);
                Assert.NotNull((await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None)).Outputs);
                Assert.Equal("0", await ScalarAsync(npgsqlConnection_Storage, text_Count));

                // A wrong value: nothing is stored, the machine is marked and the account told once.
                (context, workflowId) = await SolvedAsync(x => Changed(x, $"{gISScratch}-R0", y => Surface(y, irradiation: y.Irradiation * 1.01)));
                nodeServerStepResult = await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None);
                Assert.Equal(NodeJobReason.ResultMismatch, nodeServerStepResult.Reason);
                Assert.Equal("0", await ScalarAsync(npgsqlConnection_Storage, text_Count));
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND disputed_at IS NOT NULL AND disputed_job_id IS NOT NULL AND jsonb_array_length(disputed_evidence -> 'Items') = 1"));
                Assert.Equal($"{gISScratch}-R0", await ScalarAsync(npgsqlConnection, $"SELECT disputed_evidence -> 'Items' -> 0 -> 'Differences' -> 0 ->> 'Reference' FROM node.node WHERE id = '{nodeId}'"));
                Assert.Equal("1", await EventCountAsync(workflowId, NodeEventType.NodeResultsDisputed));

                (context, workflowId) = await SolvedAsync(x => Changed(x, $"{gISScratch}-R1", y => Surface(y, irradiation: y.Irradiation * 2)));
                Assert.Equal(NodeJobReason.ResultMismatch, (await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None)).Reason);
                Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT jsonb_array_length(disputed_evidence -> 'Items') FROM node.node WHERE id = '{nodeId}'"));
                Assert.Equal("0", await EventCountAsync(workflowId, NodeEventType.NodeResultsDisputed));

                // The third mark within 30 days is one only the operator can clear, so the operator is told.
                await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET disputed_at = NULL, disputed_evidence = NULL, disputed_history = ARRAY[now() - interval '2 days', now() - interval '1 day'] WHERE id = '{nodeId}';");
                (context, _) = await SolvedAsync(x => Changed(x, $"{gISScratch}-R2", y => Surface(y, irradiation: y.Irradiation * 2)));
                Assert.Equal(NodeJobReason.ResultMismatch, (await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None)).Reason);
                await WaitForAsync(npgsqlConnection, $"SELECT count(*) FROM node.alarm WHERE key = '{AlarmKey.MachineDisputed}.{nodeId:N}' AND over_at IS NULL", "1");

                // Impossible values are refused one by one, and the rest is stored under the account with the hashes of the tiles.
                Assert.True(IsKept(gISScratch_Stored.CountyId_A));
                (context, workflowId) = await SolvedAsync(x => Changed(x, $"{gISScratch}-R2", y => Surface(y, skyVisibility: 2)));
                Assert.Equal((4, 2, null), Summary(await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None)));
                Assert.Equal("4", await ScalarAsync(npgsqlConnection_Storage, text_Count));
                Assert.False(IsKept(gISScratch_Stored.CountyId_A));
                Assert.True(IsKept(gISScratch_Stored.CountyId_B));

                // A surface that is missing and one that faces elsewhere are refused as well, whichever buildings the check draws.
                (context, _) = await SolvedAsync(x => Changed(x, $"{gISScratch}-R2", y => y, 1));
                Assert.Equal((4, 2, null), Summary(await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None)));
                (context, _) = await SolvedAsync(x => Changed(x, $"{gISScratch}-R1", y => Surface(y, normal: new Geometry.Spatial.Classes.Vector3D(-y.Normal!.X, -y.Normal.Y, -y.Normal.Z))));
                Assert.Equal((4, 2, null), Summary(await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None)));

                (context, workflowId) = await SolvedAsync();
                Assert.Equal((6, 0, null), Summary(await nodeStoreSolarRadiationServerStep.ExecuteAsync(context, CancellationToken.None)));
                Assert.Equal("6", await ScalarAsync(npgsqlConnection_Storage, text_Count));
                Assert.Equal("6", await ScalarAsync(npgsqlConnection_Storage, $"{text_Count} AND user_email = '{nodeUser.Email}' AND solver_version = 1 AND building_model_id IS NOT NULL"));
                foreach (BuildingSolarRadiationTileBuilding building in buildingSolarRadiationTiles.SelectMany(x => x.Buildings!).Where(x => x.InputHashes is not null))
                {
                    foreach ((string radius, string inputHash) in building.InputHashes!)
                    {
                        Assert.Equal(inputHash, await ScalarAsync(npgsqlConnection_Storage, $"SELECT input_hash FROM building_solar_radiation WHERE county_id = {gISScratch_Stored.CountyId_A} AND reference = '{building.Reference}' AND radius = {radius}"));
                    }
                }

                foreach (double radius in new double[] { 0, 50 })
                {
                    List<BuildingSolarRadiationResult>? buildingSolarRadiationResults_Stored = await new BuildingSolarRadiationPostgreSQLConverter(connectionData_Storage).GetItemsByReferencesAsync([$"{gISScratch}-R0"], gISScratch_Stored.CountyId_A, radius: radius, includeShadingFactors: true);
                    BuildingSolarRadiationResult buildingSolarRadiationResult_Node = buildingSolarRadiationTileResults.SelectMany(x => x.BuildingSolarRadiationResults!).Single(x => x.Reference == $"{gISScratch}-R0" && x.Radius == radius);
                    Assert.Equal(
                        buildingSolarRadiationResult_Node.SurfaceSolarRadiations!.Select(x => Core.Convert.ToSystem_String(x)).Order(StringComparer.Ordinal),
                        Assert.Single(buildingSolarRadiationResults_Stored!).SurfaceSolarRadiations!.Select(x => Core.Convert.ToSystem_String(x)).Order(StringComparer.Ordinal));
                }
            }
            finally
            {
                await CleanGISScratchAsync(connectionData_Main, connectionData_Storage);
            }

            static SurfaceSolarRadiation Surface(SurfaceSolarRadiation x, double? irradiation = null, double? skyVisibility = null, Geometry.Spatial.Classes.Vector3D? normal = null)
            {
                return new SurfaceSolarRadiation(x.Reference, x.Area, normal ?? x.Normal, skyVisibility ?? x.SkyVisibility, x.GroundVisibility, irradiation ?? x.Irradiation, x.Beam, x.Diffuse, x.Ground, x.IrradiationUnshaded, x.Energy, x.ShadingFactors);
            }

            // The results of a tile with the surfaces of one building changed, at every radius, and the first ones left out.
            static BuildingSolarRadiationTileResult Changed(BuildingSolarRadiationTileResult buildingSolarRadiationTileResult, string reference, Func<SurfaceSolarRadiation, SurfaceSolarRadiation> func, int count_Skipped = 0)
            {
                IEnumerable<BuildingSolarRadiationResult> buildingSolarRadiationResults = buildingSolarRadiationTileResult.BuildingSolarRadiationResults!.Select(x => x.Reference != reference ? x :
                    new BuildingSolarRadiationResult(x.Reference, x.CountyId, x.BuildingModelId, x.Radius, x.SolverVersion, x.WeatherSourceType, x.WeatherSourceId, x.WeatherPeriodStart, x.WeatherPeriodEnd, x.UserEmail, x.CreatedAt, x.SurfaceSolarRadiations!.Skip(count_Skipped).Select(func)));
                return new BuildingSolarRadiationTileResult(buildingSolarRadiationTileResult.CountyId, buildingSolarRadiationResults, buildingSolarRadiationTileResult.ProcessedBuildingCount, 0, 0, 0, 0, null);
            }
        }
    }
}
