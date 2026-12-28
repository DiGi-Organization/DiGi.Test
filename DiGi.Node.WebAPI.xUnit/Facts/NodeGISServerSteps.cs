using DiGi.EPW.Classes;
using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.PostgreSQL;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.GIS.PostgreSQL.Solar.Enums;
using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.WebAPI.Classes;
using DiGi.PostgreSQL.Classes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using BuildingModel = DiGi.Analytical.Building.Classes.BuildingModel;
using SolarFacts = DiGi.GIS.PostgreSQL.Solar.xUnit.Facts;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        // The scratch rows of the GIS test databases begin with this.
        internal const string gISScratch = "XUNIT-NODE-TILES";

        // The county parts of the facts: A with four buildings near one weather station, B with one building across the border of A, C with one near another station.
        // The seeding and reading helpers are internal for the start-to-finish fact of DiGi.Node.UI.xUnit.
        internal sealed record GISScratch(int CountyId_A, int CountyId_B, int CountyId_C, int EPWFileId, ConnectionData Main, ConnectionData Storage);

        private static ConnectionData? GISConnectionData(string fileName)
        {
            string? directory = Core.xUnit.Query.UserFilesDirectory(typeof(Facts).Assembly);
            string? path = directory is null ? null : Path.Combine(directory, fileName);
            return path is not null && File.Exists(path) ? DiGi.PostgreSQL.Create.ConnectionData(DiGi.PostgreSQL.Create.PostgreSQLConfigurationFile(path)) : null;
        }

        private static async Task<NpgsqlConnection> OpenGISAsync(ConnectionData connectionData)
        {
            NpgsqlConnection? result = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData);
            Assert.NotNull(result);
            await result.OpenAsync();
            return result;
        }

        private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        // Only the throwaway databases of the GIS facts, never the ones a host reads.
        internal static (ConnectionData Main, ConnectionData Storage) GISTestConnectionDatas()
        {
            ConnectionData? connectionData_Main = GISConnectionData("GIS_PostgreSQL_Main_Test.conf");
            ConnectionData? connectionData_Storage = GISConnectionData("GIS_PostgreSQL_Storage_Test.conf");
            Skip.If(connectionData_Main is null || connectionData_Storage is null, "GIS_PostgreSQL_Main_Test.conf and GIS_PostgreSQL_Storage_Test.conf are needed in DiGi.Test/user files.");
            foreach (ConnectionData? connectionData_Host in new[] { GISConnectionData("GIS_PostgreSQL_Main.conf"), GISConnectionData("GIS_PostgreSQL_Storage.conf") })
            {
                foreach (ConnectionData connectionData in new[] { connectionData_Main!, connectionData_Storage! })
                {
                    Skip.If(connectionData_Host is not null && string.Equals(connectionData.Host, connectionData_Host.Host, StringComparison.OrdinalIgnoreCase) && string.Equals(connectionData.Database, connectionData_Host.Database, StringComparison.OrdinalIgnoreCase), "A test configuration names the database of a host.");
                }
            }

            Skip.IfNot(DiGi.PostgreSQL.Query.IsAvailable(connectionData_Main!) && DiGi.PostgreSQL.Query.IsAvailable(connectionData_Storage!), "The GIS test databases are not reachable.");
            return (connectionData_Main!, connectionData_Storage!);
        }

        internal static async Task CleanGISScratchAsync(ConnectionData connectionData_Main, ConnectionData connectionData_Storage)
        {
            await using NpgsqlConnection npgsqlConnection_Main = await OpenGISAsync(connectionData_Main);
            await using NpgsqlConnection npgsqlConnection_Storage = await OpenGISAsync(connectionData_Storage);
            List<int> countyIds = [];
            await using (NpgsqlCommand npgsqlCommand = new($"SELECT id FROM administrative_areal_2d WHERE reference LIKE '{gISScratch}-%';", npgsqlConnection_Main))
            await using (NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync())
            {
                while (await npgsqlDataReader.ReadAsync())
                {
                    countyIds.Add(npgsqlDataReader.GetInt32(0));
                }
            }

            foreach (int countyId in countyIds)
            {
                await ExecuteAsync(npgsqlConnection_Main, $"DROP TABLE IF EXISTS building_2d_{countyId};");
                await ExecuteAsync(npgsqlConnection_Storage, $"DROP TABLE IF EXISTS building_model_{countyId}; DROP TABLE IF EXISTS building_solar_radiation_{countyId};");
            }

            await ExecuteAsync(npgsqlConnection_Main, $"DELETE FROM administrative_areal_2d WHERE reference LIKE '{gISScratch}-%'; DELETE FROM epw_file WHERE name LIKE '{gISScratch}-%';");
        }

        private static async Task StoreGISModelAsync(GISScratch gISScratch_Stored, int countyId, BuildingModel buildingModel)
        {
            GIS.PostgreSQL.Classes.BuildingModel? buildingModel_Stored = buildingModel.ToPostgreSQL(countyId);
            Assert.NotNull(buildingModel_Stored);
            PostgreSQLUpdateResult? postgreSQLUpdateResult = await new BuildingModelPostgreSQLConverter(gISScratch_Stored.Storage, DiGi.Analytical.Building.Enums.BuildingModelDetailLevel.Component).UpdateAsync([buildingModel_Stored]);
            Assert.Equal(1, postgreSQLUpdateResult?.Ids.Count);
        }

        internal static async Task<GISScratch> SeedGISScratchAsync(ConnectionData connectionData_Main, ConnectionData connectionData_Storage)
        {
            await CleanGISScratchAsync(connectionData_Main, connectionData_Storage);

            double x = SolarFacts.SolarFixture_Origin.X;
            double y = SolarFacts.SolarFixture_Origin.Y;
            await using NpgsqlConnection npgsqlConnection = await OpenGISAsync(connectionData_Main);
            Assert.True(await npgsqlConnection.TableAsync_EPWFile());

            string json = SolarFacts.SolarFixture_EPWFile().ToJsonObject()!.ToJsonString();
            List<int> ePWFileIds = [];
            foreach (double x_Station in new[] { x, x + 50000 })
            {
                await using NpgsqlCommand npgsqlCommand = new($"INSERT INTO epw_file (name, x, y, object) VALUES ('{gISScratch}-{ePWFileIds.Count}', @x, @y, @object::jsonb) RETURNING id;", npgsqlConnection);
                npgsqlCommand.Parameters.AddWithValue("x", x_Station);
                npgsqlCommand.Parameters.AddWithValue("y", y);
                npgsqlCommand.Parameters.AddWithValue("object", json);
                ePWFileIds.Add((int)(await npgsqlCommand.ExecuteScalarAsync())!);
            }

            // The search for neighbours reads only the county parts whose box it reaches. The tray tasks read the stored object of
            // every county part in the database, so each part carries a real one: a row left by a run that was cut off, or seen by
            // a project running at the same time, then does not fail their facts.
            List<Point2D> point2Ds = [new(x - 100, y - 100), new(x + 60000, y - 100), new(x + 60000, y + 1000), new(x - 100, y + 1000)];
            PolygonalFace2D? polygonalFace2D = Geometry.Planar.Create.PolygonalFace2D(new Polygon2D(point2Ds));
            Assert.NotNull(polygonalFace2D);
            List<int> countyIds = [];
            foreach (string name in new[] { "A", "B", "C" })
            {
                GIS.Classes.AdministrativeDivision administrativeDivision = new(Guid.NewGuid(), $"{gISScratch}-{name}", $"{gISScratch}-{name}", polygonalFace2D, GIS.Enums.AdministrativeDivisionType.county, gISScratch);
                await using NpgsqlCommand npgsqlCommand = new($"INSERT INTO administrative_areal_2d (reference, code, name, type_id, min_x, min_y, max_x, max_y, object) VALUES ('{gISScratch}-{name}', '{gISScratch}-{name}', '{gISScratch}', @type_id, {Text(x - 100)}, {Text(y - 100)}, {Text(x + 60000)}, {Text(y + 1000)}, @object::jsonb) RETURNING id;", npgsqlConnection);
                npgsqlCommand.Parameters.AddWithValue("type_id", (int)GIS.PostgreSQL.Enums.AdministrativeArealType.County);
                npgsqlCommand.Parameters.AddWithValue("object", administrativeDivision.ToJsonObject()!.ToJsonString());
                countyIds.Add((int)(await npgsqlCommand.ExecuteScalarAsync())!);
            }

            GISScratch result = new(countyIds[0], countyIds[1], countyIds[2], ePWFileIds[0], connectionData_Main, connectionData_Storage);

            // R2 is 400 m away, so in another tile. M has no model. B1 belongs to the other county part and shades R0 and R1.
            foreach ((int countyId, string reference, double dx, double dy, double height, bool hasModel) in new[]
            {
                (result.CountyId_A, "R0", 1d, 1d, 10d, true),
                (result.CountyId_A, "R1", 30d, 1d, 20d, true),
                (result.CountyId_A, "R2", 400d, 1d, 10d, true),
                (result.CountyId_A, "M", 60d, 1d, 10d, false),
                (result.CountyId_B, "B1", 15d, -20d, 30d, true),
                (result.CountyId_C, "C1", 50000d, 1d, 10d, true)
            })
            {
                Assert.True(await npgsqlConnection.TableAsync_Building2D_Partition(countyId));
                await ExecuteAsync(npgsqlConnection, $"INSERT INTO building_2d (county_id, reference, min_x, min_y, max_x, max_y, object) VALUES ({countyId}, '{gISScratch}-{reference}', {Text(x + dx)}, {Text(y + dy)}, {Text(x + dx + 10)}, {Text(y + dy + 10)}, '{{}}'::jsonb);");
                if (hasModel)
                {
                    await StoreGISModelAsync(result, countyId, SolarFacts.SolarFixture_Box($"{gISScratch}-{reference}", dx, dy, 10, 10, height));
                }
            }

            return result;
        }

        private static NodeBuildingTilesServerStep TilesStep(NodeWebAPIHost nodeWebAPIHost, GISScratch? gISScratch_Read)
        {
            return new NodeBuildingTilesServerStep(
                nodeWebAPIHost.Converter,
                nodeWebAPIHost.ServiceState,
                nodeWebAPIHost.Services.GetRequiredService<NodeArtifactDisk>(),
                gISScratch_Read is null ? null : new Building2DPostgreSQLConverter(gISScratch_Read.Main),
                gISScratch_Read is null ? null : new BuildingModelPostgreSQLConverter(gISScratch_Read.Storage, DiGi.Analytical.Building.Enums.BuildingModelDetailLevel.Component),
                gISScratch_Read is null ? null : new BuildingSolarRadiationPostgreSQLConverter(gISScratch_Read.Storage),
                gISScratch_Read is null ? null : new EPWFilePostgreSQLConverter(gISScratch_Read.Main),
                nodeWebAPIHost.Services.GetRequiredService<NodeResultOverviewCache>());
        }

        private static NodeEPWServerStep WeatherStep(NodeWebAPIHost nodeWebAPIHost, GISScratch? gISScratch_Read)
        {
            return new NodeEPWServerStep(
                nodeWebAPIHost.Converter,
                nodeWebAPIHost.ServiceState,
                nodeWebAPIHost.Services.GetRequiredService<NodeArtifactDisk>(),
                gISScratch_Read is null ? null : new Building2DPostgreSQLConverter(gISScratch_Read.Main),
                gISScratch_Read is null ? null : new EPWFilePostgreSQLConverter(gISScratch_Read.Main));
        }

        internal static T ReadArtifact<T>(string sha256)
            where T : class, Core.Interfaces.ISerializableObject
        {
            T? result = Core.Convert.ToDiGi<T>(Encoding.UTF8.GetString(Unzip(File.ReadAllBytes(Path.Combine(artifactsDirectory, sha256[..2], sha256 + ".gz")))))?.Single();
            Assert.NotNull(result);
            return result;
        }

        /// <summary>
        /// Verifies which parameters the GIS steps take: the defaults, at most 50 county parts, each radius once and ascending, and nothing unknown, of another type or out of range (DiGi.Node#15).
        /// </summary>
        [Fact]
        public void NodeBuildingTilesParameters_Checked()
        {
            NodeBuildingTilesParameters? nodeBuildingTilesParameters = Create.NodeBuildingTilesParameters("{\"countyIds\":[7,5,7.0]}");
            Assert.NotNull(nodeBuildingTilesParameters);
            Assert.Equal([7, 5], nodeBuildingTilesParameters.CountyIds);
            Assert.Equal([0, 50, 100], nodeBuildingTilesParameters.Radii);
            Assert.False(nodeBuildingTilesParameters.IncludeUnknownAge);
            Assert.Equal((BuildingSelection.Missing, null, 250, 400), (nodeBuildingTilesParameters.Selection, nodeBuildingTilesParameters.BuildingCountMax, nodeBuildingTilesParameters.TileSize, nodeBuildingTilesParameters.ReceiverCountMax));

            nodeBuildingTilesParameters = Create.NodeBuildingTilesParameters("{\"countyIds\":[5],\"radii\":[50,0,50],\"selection\":2,\"includeUnknownAge\":true,\"buildingCountMax\":3,\"tileSize\":500,\"receiverCountMax\":100}");
            Assert.NotNull(nodeBuildingTilesParameters);
            Assert.Equal([0, 50], nodeBuildingTilesParameters.Radii);
            Assert.True(nodeBuildingTilesParameters.IncludeUnknownAge);
            Assert.Equal((BuildingSelection.MissingOrChanged, 3, 500, 100), (nodeBuildingTilesParameters.Selection, nodeBuildingTilesParameters.BuildingCountMax, nodeBuildingTilesParameters.TileSize, nodeBuildingTilesParameters.ReceiverCountMax));

            Assert.Equal(50, Create.NodeBuildingTilesParameters($"{{\"countyIds\":[{string.Join(",", Enumerable.Range(1, 50))}]}}")?.CountyIds.Count);
            foreach (string? parametersJson in new[]
            {
                null, "", "[]", "{", "{}", "{\"countyIds\":[]}", "{\"countyIds\":5}", "{\"countyIds\":[\"5\"]}", "{\"countyIds\":[5.5]}",
                $"{{\"countyIds\":[{string.Join(",", Enumerable.Range(1, 51))}]}}",
                "{\"countyIds\":[5],\"radii\":[]}", "{\"countyIds\":[5],\"radii\":[501]}", "{\"countyIds\":[5],\"radii\":[-1]}", "{\"countyIds\":[5],\"radii\":[0,1,2,3,4,5,6,7,8,9,10]}",
                "{\"countyIds\":[5],\"tileSize\":49}", "{\"countyIds\":[5],\"buildingCountMax\":0}", "{\"countyIds\":[5],\"skipExisting\":true}", "{\"countyIds\":[5],\"selection\":0}", "{\"countyIds\":[5],\"selection\":4}", "{\"countyIds\":[5],\"selection\":\"2\"}", "{\"countyIds\":[5],\"includeUnknownAge\":1}", "{\"countyIds\":[5],\"other\":1}"
            })
            {
                Assert.Null(Create.NodeBuildingTilesParameters(parametersJson));
            }
        }

        /// <summary>
        /// Verifies that both GIS steps are offered by the running service, and that their declared types are what the check of a workflow uses: they fit the solar step, and a wrong binding is refused (DiGi.Node#15).
        /// </summary>
        [MediumFact]
        public async Task NodeGISServerSteps_Bindings()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Dictionary<string, PackageManifest> packageManifests = nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>().NodeServerSteps.ToDictionary(x => $"{x.PackageManifest.Name}@{x.PackageManifest.Version}", x => x.PackageManifest);
            Assert.Contains($"{ServerStep.GISBuildingTiles}@1.0.0", packageManifests.Keys);
            Assert.Contains($"{ServerStep.GISEPW}@1.0.0", packageManifests.Keys);

            // The ports of digi.solar.buildingradiation (DiGi.Node.Packages.Solar).
            packageManifests["solve@1.0.0"] = new PackageManifest("solve", "1.0.0", PackageTrust.System, PackageKind.Step, 1, null, null, null, null, NodeSandboxMode.Undefined, null, null, null, null, null, null,
                packagePorts_Input: [new PackagePort("tile", NodeArtifactKind.Object, PackagePortCount.One, [typeof(BuildingSolarRadiationTile).FullName!], null), new PackagePort("weather", NodeArtifactKind.Object, PackagePortCount.One, [typeof(EPWFile).FullName!], null)],
                packagePorts_Output: [new PackagePort("results", NodeArtifactKind.Object, PackagePortCount.One, [typeof(BuildingSolarRadiationTileResult).FullName!], null)]);

            Assert.Empty(Errors("$item", "weather.weather"));
            Assert.NotEmpty(Errors("weather.weather", "weather.weather"));
            Assert.NotEmpty(Errors("$item", "tiles.tiles"));

            List<string> Errors(string binding_Tile, string binding_Weather)
            {
                NodeWorkflow nodeWorkflow = new("solar", "1.0.0", null,
                    [
                        new NodeWorkflowStep("tiles", ServerStep.GISBuildingTiles, "1.0.0", null, null, null, false),
                        new NodeWorkflowStep("weather", ServerStep.GISEPW, "1.0.0", null, null, null, false),
                        new NodeWorkflowStep("solve", "solve", "1.0.0", [new NodeWorkflowInput("tile", binding_Tile), new NodeWorkflowInput("weather", binding_Weather)], null, new NodeWorkflowMap("tiles.tiles", 1), false)
                    ], null);
                return nodeWorkflow.NodeWorkflowErrors(packageManifests.Values);
            }
        }

        /// <summary>
        /// Proves the two GIS steps on the test databases (DiGi.Node#15): one artifact for each tile with the neighbours of the other county part, a building without a model goes in without one, the same data gives the same artifacts, the input hashes and the solved results are those the solve of the tray stores, the selection <c>Missing</c> leaves out what is stored, and a building imported again has another hash.
        /// <para>Medium test (16 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeGISServerSteps_Tiles()
        {
            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = GISTestConnectionDatas();
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            try
            {
                GISScratch gISScratch_Stored = await SeedGISScratchAsync(connectionData_Main, connectionData_Storage);
                NodeServerStepContext Context(BuildingSelection selection) => new(nodeUser.UserId, Guid.NewGuid(), $"{{\"countyIds\":[{gISScratch_Stored.CountyId_A}],\"radii\":[0,50],\"selection\":{(int)selection}}}", new Dictionary<string, List<string>>());

                string sha256_Weather = Assert.Single((await WeatherStep(nodeWebAPIHost, gISScratch_Stored).ExecuteAsync(Context(BuildingSelection.Missing), CancellationToken.None)).Outputs!["weather"]);
                EPWFile ePWFile = ReadArtifact<EPWFile>(sha256_Weather);

                NodeBuildingTilesServerStep nodeBuildingTilesServerStep = TilesStep(nodeWebAPIHost, gISScratch_Stored);
                List<string> sha256s = (await nodeBuildingTilesServerStep.ExecuteAsync(Context(BuildingSelection.Missing), CancellationToken.None)).Outputs!["tiles"];
                Assert.Equal(2, sha256s.Count);
                Assert.Equal(sha256s, (await nodeBuildingTilesServerStep.ExecuteAsync(Context(BuildingSelection.All), CancellationToken.None)).Outputs!["tiles"]);
                Assert.Equal("3", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.artifact_ref WHERE owner_user_id = {nodeUser.UserId} AND role = {(int)NodeArtifactRole.Intermediate} AND expires_at IS NULL"));
                Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact_upload WHERE committed_at IS NULL"));
                Assert.Empty(Directory.GetDirectories(Path.Combine(artifactsDirectory, "uploads")));

                List<BuildingSolarRadiationTile> buildingSolarRadiationTiles = [.. sha256s.Select(ReadArtifact<BuildingSolarRadiationTile>)];
                Assert.All(buildingSolarRadiationTiles, x => Assert.Equal(gISScratch_Stored.CountyId_A, x.CountyId));
                Assert.Equal([$"{gISScratch}-M", $"{gISScratch}-R0", $"{gISScratch}-R1"], buildingSolarRadiationTiles[0].Buildings!.Select(x => x.Reference));
                Assert.Equal([$"{gISScratch}-R2"], buildingSolarRadiationTiles[1].Buildings!.Select(x => x.Reference));
                Assert.Contains($"{gISScratch}-B1", buildingSolarRadiationTiles[0].BuildingModels_Context!.Select(x => x.TryGetValue(GIS.Analytical.Enums.BuildingModelParameter.Reference, out string? reference) ? reference : null));

                BuildingSolarRadiationTileBuilding buildingSolarRadiationTileBuilding_M = buildingSolarRadiationTiles[0].Buildings![0];
                Assert.Null(buildingSolarRadiationTileBuilding_M.BuildingModel);
                Assert.Null(buildingSolarRadiationTileBuilding_M.InputHashes);
                Dictionary<string, Dictionary<string, string>> inputHashes = buildingSolarRadiationTiles.SelectMany(x => x.Buildings!).Where(x => x.InputHashes is not null).ToDictionary(x => x.Reference!, x => x.InputHashes!);
                Assert.Equal(3, inputHashes.Count);
                Assert.All(inputHashes.Values, x => Assert.Equal(["0", "50"], x.Keys.Order(StringComparer.Ordinal)));
                Assert.All(buildingSolarRadiationTiles.SelectMany(x => x.Buildings!).Where(x => x.BuildingModel is not null), x => Assert.Equal(gISScratch_Stored.EPWFileId, x.EPWFileId));

                // The count beside the source takes the same selection (25 §3.2): the two tiles and their four buildings.
                NodeSourceCount nodeSourceCount = (await nodeBuildingTilesServerStep.CountAsync(Context(BuildingSelection.Missing).ParametersJson, CancellationToken.None))!;
                Assert.Equal((2, 4L), (nodeSourceCount.ElementCount, nodeSourceCount.UnitCount));

                // A trial gives a few of the same tiles, the same ones every time, so the full run reuses what was solved for them (25 §3.3).
                await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.setting (key, source, value) VALUES ('trial.elements', {(int)NodeSettingSource.Platform}, 1)");
                NodeServerStepContext context_Trial = new(nodeUser.UserId, Guid.NewGuid(), Context(BuildingSelection.Missing).ParametersJson, new Dictionary<string, List<string>>(), true);
                string sha256_Trial = Assert.Single((await nodeBuildingTilesServerStep.ExecuteAsync(context_Trial, CancellationToken.None)).Outputs!["tiles"]);
                Assert.Contains(sha256_Trial, sha256s);
                Assert.Equal(sha256_Trial, Assert.Single((await nodeBuildingTilesServerStep.ExecuteAsync(context_Trial, CancellationToken.None)).Outputs!["tiles"]));

                // What a node makes of the artifacts.
                Dictionary<(string Reference, double Radius), string> results = buildingSolarRadiationTiles
                    .SelectMany(x => x.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0, 50] })!.BuildingSolarRadiationResults!)
                    .ToDictionary(x => (x.Reference!, x.Radius), SurfaceText);

                // What the tray stores.
                GISPostgreSQLConverterManager gISPostgreSQLConverterManager = GISConverterManager();
                PostgreSQLBuildingSolarRadiationSolveTask postgreSQLBuildingSolarRadiationSolveTask = new(gISPostgreSQLConverterManager)
                {
                    PostgreSQLBuildingSolarRadiationSolveOptions = new PostgreSQLBuildingSolarRadiationSolveOptions() { CountyIds = [gISScratch_Stored.CountyId_A], Radii = [0, 50] }
                };
                TaskCompletionSource taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
                postgreSQLBuildingSolarRadiationSolveTask.Stopped += (_, _) => taskCompletionSource.TrySetResult();
                postgreSQLBuildingSolarRadiationSolveTask.Start();
                await taskCompletionSource.Task.WaitAsync(TimeSpan.FromSeconds(60));
                Assert.Null(postgreSQLBuildingSolarRadiationSolveTask.Exception);

                // Without a radius the read gives one result for each building.
                List<GIS.Classes.BuildingSolarRadiationResult> buildingSolarRadiationResults = [];
                foreach (double radius in new double[] { 0, 50 })
                {
                    buildingSolarRadiationResults.AddRange(await new BuildingSolarRadiationPostgreSQLConverter(connectionData_Storage).GetItemsByReferencesAsync(inputHashes.Keys, gISScratch_Stored.CountyId_A, radius: radius, includeShadingFactors: true) ?? []);
                }

                Assert.Equal(6, buildingSolarRadiationResults.Count);
                Assert.Equal(6, results.Count);
                Assert.All(buildingSolarRadiationResults, x => Assert.Equal(SurfaceText(x), results[(x.Reference!, x.Radius)]));

                await using (NpgsqlConnection npgsqlConnection_Storage = await OpenGISAsync(connectionData_Storage))
                {
                    foreach ((string reference, Dictionary<string, string> inputHashes_Building) in inputHashes)
                    {
                        foreach ((string radius, string inputHash) in inputHashes_Building)
                        {
                            Assert.Equal(inputHash, await ScalarAsync(npgsqlConnection_Storage, $"SELECT input_hash FROM building_solar_radiation WHERE county_id = {gISScratch_Stored.CountyId_A} AND reference = '{reference}' AND radius = {radius};"));
                        }
                    }
                }

                // Only the building without a model still has no result.
                BuildingSolarRadiationTile buildingSolarRadiationTile_Rest = ReadArtifact<BuildingSolarRadiationTile>(Assert.Single((await nodeBuildingTilesServerStep.ExecuteAsync(Context(BuildingSelection.Missing), CancellationToken.None)).Outputs!["tiles"]));
                Assert.Equal([$"{gISScratch}-M"], buildingSolarRadiationTile_Rest.Buildings!.Select(x => x.Reference));

                // The neighbour in the other county part grows: R0 with neighbours is another input, R0 alone is not.
                await StoreGISModelAsync(gISScratch_Stored, gISScratch_Stored.CountyId_B, SolarFacts.SolarFixture_Box($"{gISScratch}-B1", 15, -20, 10, 10, 35));
                Dictionary<string, string> inputHashes_R0 = ReadArtifact<BuildingSolarRadiationTile>((await nodeBuildingTilesServerStep.ExecuteAsync(Context(BuildingSelection.All), CancellationToken.None)).Outputs!["tiles"][0]).Buildings![1].InputHashes!;
                Assert.Equal(inputHashes[$"{gISScratch}-R0"]["0"], inputHashes_R0["0"]);
                Assert.NotEqual(inputHashes[$"{gISScratch}-R0"]["50"], inputHashes_R0["50"]);
            }
            finally
            {
                await CleanGISScratchAsync(connectionData_Main, connectionData_Storage);
            }

            static string SurfaceText(GIS.Classes.BuildingSolarRadiationResult buildingSolarRadiationResult)
            {
                return string.Join("\n", buildingSolarRadiationResult.SurfaceSolarRadiations!.Select(x => Core.Convert.ToSystem_String(x)).Order(StringComparer.Ordinal));
            }

            static GISPostgreSQLConverterManager GISConverterManager()
            {
                GISPostgreSQLConverterManager? result = GIS.PostgreSQL.Create.GISPostgreSQLConverterManager(Core.xUnit.Query.UserFilesDirectory(typeof(Facts).Assembly), "GIS_PostgreSQL_Main_Test.conf", "GIS_PostgreSQL_Storage_Test.conf");
                Assert.NotNull(result);
                return result;
            }
        }

        /// <summary>
        /// Proves what the GIS steps refuse, and that nothing is stored then (DiGi.Node#15): 51 county parts, buildings of two weather stations, more tiles than a step may have jobs, and an account whose space is used up. In a workflow the reason becomes the reason of its end, and without GIS data the step fails and the service goes on.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeGISServerSteps_Refusals()
        {
            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = GISTestConnectionDatas();
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeServerStepContext Context(string parametersJson) => new(nodeUser.UserId, Guid.NewGuid(), parametersJson, new Dictionary<string, List<string>>());
            try
            {
                GISScratch gISScratch_Stored = await SeedGISScratchAsync(connectionData_Main, connectionData_Storage);
                NodeBuildingTilesServerStep nodeBuildingTilesServerStep = TilesStep(nodeWebAPIHost, gISScratch_Stored);
                NodeEPWServerStep nodeEPWServerStep = WeatherStep(nodeWebAPIHost, gISScratch_Stored);
                string parametersJson = $"{{\"countyIds\":[{gISScratch_Stored.CountyId_A}],\"radii\":[0]}}";

                foreach (string parametersJson_Refused in new[] { $"{{\"countyIds\":[{string.Join(",", Enumerable.Range(1, 51))}]}}", $"{{\"countyIds\":[{gISScratch_Stored.CountyId_A},{gISScratch_Stored.CountyId_C}]}}" })
                {
                    Assert.Equal(NodeJobReason.ParametersRefused, (await nodeBuildingTilesServerStep.ExecuteAsync(Context(parametersJson_Refused), CancellationToken.None)).Reason);
                    Assert.Equal(NodeJobReason.ParametersRefused, (await nodeEPWServerStep.ExecuteAsync(Context(parametersJson_Refused), CancellationToken.None)).Reason);
                }

                // A weather file whose licence does not allow passing it on never becomes an artifact.
                await using (NpgsqlConnection npgsqlConnection_Main = await OpenGISAsync(connectionData_Main))
                {
                    const string update = "UPDATE epw_file SET object = jsonb_set(object, '{Location,Source}', to_jsonb('";
                    string where = $"'::text)) WHERE name LIKE '{gISScratch}-%' AND object->'Location' ? 'Source';";
                    await ExecuteAsync(npgsqlConnection_Main, $"{update}IWEC Data{where}");
                    Assert.Equal(NodeJobReason.WeatherNotShareable, (await nodeEPWServerStep.ExecuteAsync(Context(parametersJson), CancellationToken.None)).Reason);
                    Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact_ref"));
                    await ExecuteAsync(npgsqlConnection_Main, $"{update}IMGW{where}");
                }

                // Eleven buildings 300 m apart are eleven tiles.
                await ExecuteAsync(npgsqlConnection, "INSERT INTO node.setting (key, source, value) VALUES ('workflows.maxJobsPerStep', 1, 10);");
                await using (NpgsqlConnection npgsqlConnection_Main = await OpenGISAsync(connectionData_Main))
                {
                    double x = SolarFacts.SolarFixture_Origin.X;
                    double y = SolarFacts.SolarFixture_Origin.Y;
                    await ExecuteAsync(npgsqlConnection_Main, $"INSERT INTO building_2d (county_id, reference, min_x, min_y, max_x, max_y, object) SELECT {gISScratch_Stored.CountyId_B}, '{gISScratch}-T' || i, {Text(x)} + i * 300, {Text(y)}, {Text(x)} + i * 300 + 10, {Text(y)} + 10, '{{}}'::jsonb FROM generate_series(1, 11) i;");
                }

                Assert.Equal(NodeJobReason.FanOutLimitExceeded, (await nodeBuildingTilesServerStep.ExecuteAsync(Context($"{{\"countyIds\":[{gISScratch_Stored.CountyId_B}],\"radii\":[0]}}"), CancellationToken.None)).Reason);
                Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact_ref"));

                // A county part nobody has gives an empty collection, which the map reports.
                Assert.Empty((await nodeBuildingTilesServerStep.ExecuteAsync(Context("{\"countyIds\":[-5]}"), CancellationToken.None)).Outputs!["tiles"]);

                string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}");
                await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact SET stored_bytes = {20 * Limit.GigabyteBytes} WHERE sha256 = '{sha256}'");
                Assert.Equal(NodeJobReason.QuotaExceeded, (await nodeBuildingTilesServerStep.ExecuteAsync(Context(parametersJson), CancellationToken.None)).Reason);
                Assert.Equal(NodeJobReason.QuotaExceeded, (await nodeEPWServerStep.ExecuteAsync(Context(parametersJson), CancellationToken.None)).Reason);
                await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact SET stored_bytes = 100 WHERE sha256 = '{sha256}'");
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact_ref"));
                Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact_upload"));

                NodeServerStepQueue nodeServerStepQueue = new([nodeBuildingTilesServerStep], TimeProvider.System);
                using NodeServerStepService nodeServerStepService = FactServerStepService(nodeWebAPIHost, nodeServerStepQueue);
                await nodeServerStepService.StartAsync(CancellationToken.None);
                await AssertEndAsync(parametersJson, "10,0");
                await AssertEndAsync("{\"countyIds\":[]}", $"11,{(int)NodeJobReason.ParametersRefused}");

                // The jobs over the two tiles would reserve more than the account may store: the step ends before it stores a tile. What an earlier run finished may be taken over, so it counts for the account.
                Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "quota.solve", "1.0.0", null, null, null, null);
                await ExecuteAsync(npgsqlConnection, "INSERT INTO node.setting (key, source, value) VALUES ('artifacts.quotaGB', 1, 1);");
                await AssertTilesAsync(600, "11,0");
                await AssertTilesAsync(100, "10,2");
                await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.job (id, user_id, email, package_id, target, created_by, input, status, memo_key, finished_at) VALUES (gen_random_uuid(), {nodeUser.UserId}, '{nodeUser.Email}', '{packageId}', 2, 1, '{{}}', 10, 'earlier', now());");
                await AssertTilesAsync(600, "10,2");
                await nodeServerStepService.StopAsync(CancellationToken.None);

                async Task AssertTilesAsync(int outputMiB, string expected)
                {
                    JsonObject jsonObject = new()
                    {
                        ["Kind"] = (int)PackageKind.Step,
                        ["Limits"] = new PackageLimits(null, 256, null, outputMiB).ToJsonObject(),
                        ["Inputs"] = new JsonArray(new PackagePort("tile", NodeArtifactKind.Object, PackagePortCount.One, [typeof(BuildingSolarRadiationTile).FullName!], null).ToJsonObject()),
                        ["Outputs"] = new JsonArray(new PackagePort("table", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"]).ToJsonObject()),
                    };
                    await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET manifest = manifest || '{jsonObject.ToJsonString()}'::jsonb WHERE id = '{packageId}'");
                    string packageSha256 = (await ScalarAsync(npgsqlConnection, $"SELECT sha256 FROM node.package WHERE id = '{packageId}'"))!;

                    NodeWorkflowStep[] nodeWorkflowSteps =
                    [
                        new NodeWorkflowStep("tiles", ServerStep.GISBuildingTiles, "1.0.0", null, parametersJson, null, false),
                        new NodeWorkflowStep("solve", "quota.solve", "1.0.0", [new NodeWorkflowInput("tile", "$item")], null, new NodeWorkflowMap("tiles.tiles", 1), false)
                    ];
                    NodeWorkflowRun nodeWorkflowRun = new(Guid.NewGuid(), nodeUser, null, new NodeWorkflow("quota", "1.0.0", null, nodeWorkflowSteps, null), "hash", "{}", NodeJobTarget.OwnNodes, null, NodeJobCreator.User, new Dictionary<string, string>() { ["tiles"] = $"{ServerStep.GISBuildingTiles}@1.0.0", ["solve"] = packageSha256 });
                    Assert.NotNull((await nodeWebAPIHost.Converter.InsertNodeWorkflowAsync(nodeWorkflowRun, 0)).WorkflowId);
                    Assert.Equal(NodeWorkflowStatus.Running, await nodeWebAPIHost.Converter.RunNodeWorkflowAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.HeartbeatSignal, nodeServerStepQueue, TimeProvider.System, nodeWorkflowRun.Id));
                    await WaitForAsync(npgsqlConnection, $"SELECT concat_ws(',', status, COALESCE(jsonb_array_length(outputs -> 'tiles'), 0)) FROM node.workflow_step WHERE workflow_id = '{nodeWorkflowRun.Id}' AND step_id = 'tiles'", expected);
                    if (expected.StartsWith("11", StringComparison.Ordinal))
                    {
                        await WaitForAsync(npgsqlConnection, $"SELECT concat_ws(',', status, reason) FROM node.workflow WHERE id = '{nodeWorkflowRun.Id}'", $"11,{(int)NodeJobReason.QuotaExceeded}");
                    }

                    await ExecuteAsync(npgsqlConnection, $"UPDATE node.workflow SET status = 11, finished_at = now(), reserved_bytes = 0 WHERE id = '{nodeWorkflowRun.Id}' AND status < 10;");
                }

                NodeServerStepQueue nodeServerStepQueue_WithoutGIS = new([TilesStep(nodeWebAPIHost, null)], TimeProvider.System);
                using NodeServerStepService nodeServerStepService_WithoutGIS = FactServerStepService(nodeWebAPIHost, nodeServerStepQueue_WithoutGIS);
                await nodeServerStepService_WithoutGIS.StartAsync(CancellationToken.None);
                nodeServerStepQueue = nodeServerStepQueue_WithoutGIS;
                await AssertEndAsync(parametersJson, $"11,{(int)NodeJobReason.Crash}");
                await nodeServerStepService_WithoutGIS.StopAsync(CancellationToken.None);

                async Task AssertEndAsync(string parametersJson_Step, string expected)
                {
                    NodeWorkflow nodeWorkflow = new("fact", "1.0.0", null, [new NodeWorkflowStep("tiles", ServerStep.GISBuildingTiles, "1.0.0", null, parametersJson_Step, null, false)], null);
                    NodeWorkflowRun nodeWorkflowRun = new(Guid.NewGuid(), nodeUser, null, nodeWorkflow, "hash", "{}", NodeJobTarget.OwnNodes, null, NodeJobCreator.User, new Dictionary<string, string>() { ["tiles"] = $"{ServerStep.GISBuildingTiles}@1.0.0" });
                    Assert.NotNull((await nodeWebAPIHost.Converter.InsertNodeWorkflowAsync(nodeWorkflowRun, 0)).WorkflowId);
                    Assert.Equal(NodeWorkflowStatus.Running, await nodeWebAPIHost.Converter.RunNodeWorkflowAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.HeartbeatSignal, nodeServerStepQueue, TimeProvider.System, nodeWorkflowRun.Id));
                    if (expected.StartsWith("10", StringComparison.Ordinal))
                    {
                        // The end of the only step ends the workflow at the next look.
                        await WaitForAsync(npgsqlConnection, $"SELECT status FROM node.workflow_step WHERE workflow_id = '{nodeWorkflowRun.Id}'", "10");
                        _ = await nodeWebAPIHost.Converter.RunNodeWorkflowAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.HeartbeatSignal, nodeServerStepQueue, TimeProvider.System, nodeWorkflowRun.Id);
                        List<string>? sha256s = JsonSerializer.Deserialize<Dictionary<string, List<string>>>((await ScalarAsync(npgsqlConnection, $"SELECT outputs::text FROM node.workflow_step WHERE workflow_id = '{nodeWorkflowRun.Id}'"))!)!["tiles"];
                        Assert.Equal(2, sha256s.Count);
                    }

                    await WaitForAsync(npgsqlConnection, $"SELECT concat_ws(',', status, reason) FROM node.workflow WHERE id = '{nodeWorkflowRun.Id}'", expected);
                }
            }
            finally
            {
                await CleanGISScratchAsync(connectionData_Main, connectionData_Storage);
            }
        }
    }
}
