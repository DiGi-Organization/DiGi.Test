using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Enums;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies, on the throwaway test databases, that the planning measure task stores the measures of BDOT10k and of each dataset per county part and grid cell, carries an LoD2 roof area to a dataset footprint through its one-to-one link, and replaces only the dataset and minimum area it computes (DiGi.GIS.PostgreSQL#128).
        /// <para>Three register buildings, one of them with an LoD2 CityGML model with a 45° roof; EUBUCCO with two footprints matching two of them, OSM with one. Everything written is removed before and after. The figures describe the test databases, not production. Medium test (two live databases).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task OpenBuildingPlanningMeasure_Task_StoresAndReplacesPerDataset()
        {
            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = TestConnectionDatas();

            string? directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            Assert.NotNull(directory);

            GISPostgreSQLConverterManager? gISPostgreSQLConverterManager = Create.GISPostgreSQLConverterManager(directory, fileName_PostgreSQL_Main_Test, fileName_PostgreSQL_Storage_Test);
            Assert.NotNull(gISPostgreSQLConverterManager);

            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();

            await using NpgsqlConnection? npgsqlConnection_Storage = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Storage);
            Assert.NotNull(npgsqlConnection_Storage);
            await npgsqlConnection_Storage.OpenAsync();

            string reference = $"xunit-open-building-match-measure-{Guid.NewGuid():N}";
            string code = $"TSTP{Guid.NewGuid():N}";
            string version = $"TST-{Guid.NewGuid():N}";
            int? countyId = null;

            try
            {
                countyId = await OpenBuildingMatch_ScratchCountyIdAsync(npgsqlConnection, reference, code);

                Assert.True(await new Building2DPostgreSQLConverter(connectionData_Main).CreateTableAsync());
                Assert.True(await Create.TableAsync_Building2D_Partition(npgsqlConnection, countyId.Value));
                await OpenBuildingMatch_InsertBuilding2DAsync(npgsqlConnection, countyId.Value, "b1", 100, 100, 10, 10);
                await OpenBuildingMatch_InsertBuilding2DAsync(npgsqlConnection, countyId.Value, "b2", 130, 100, 10, 10);
                await OpenBuildingMatch_InsertBuilding2DAsync(npgsqlConnection, countyId.Value, "b3", 500, 500, 20, 10);

                // The LoD2 model of b1: a 45° roof over its 10 m square.
                Polygon3D? polygon3D = Geometry.Spatial.Create.Polygon3D([new Point3D(0, 0, 3), new Point3D(10, 0, 3), new Point3D(10, 10, 13), new Point3D(0, 10, 13)]);
                PolygonalFace3D? polygonalFace3D = Geometry.Spatial.Create.PolygonalFace3D(polygon3D);
                Assert.NotNull(polygonalFace3D);

                Building building = new()
                {
                    CountyId = countyId.Value,
                    Reference = "b1",
                    LOD = CityGML.Enums.LOD.LOD2,
                    Year = 2025,
                };
                building.FromDiGi(new CityGML.Classes.Building("b1", 1, [new CityGML.Classes.RoofSurface("r1", polygonalFace3D)]));

                BuildingPostgreSQLConverter buildingPostgreSQLConverter = new(connectionData_Storage);
                Assert.NotNull(await buildingPostgreSQLConverter.UpdateAsync([building]));

                Assert.True(await OpenBuildingPostgreSQLConverter.CreateTablesAsync(npgsqlConnection_Storage));
                int? datasetId_EUBUCCO = await OpenBuildingPostgreSQLConverter.UpsertReleaseAsync(npgsqlConnection_Storage, new BuildingDatasetRelease("eubucco", version, DateTime.Today, licence: "ODbL-1.0"));
                int? datasetId_OSM = await OpenBuildingPostgreSQLConverter.UpsertReleaseAsync(npgsqlConnection_Storage, new BuildingDatasetRelease("osm", version, DateTime.Today, licence: "ODbL-1.0"));
                Assert.NotNull(datasetId_EUBUCCO);
                Assert.NotNull(datasetId_OSM);

                Assert.True(await Create.TableAsync_OpenBuilding2D_Partition(npgsqlConnection_Storage, Constants.TableName.EUBUCCO_Building2D, countyId.Value));
                Assert.True(await Create.TableAsync_OpenBuilding2D_Partition(npgsqlConnection_Storage, Constants.TableName.OSM_Building2D, countyId.Value));
                await OpenBuildingMatch_InsertFootprintAsync(npgsqlConnection_Storage, Constants.TableName.EUBUCCO_Building2D, countyId.Value, datasetId_EUBUCCO.Value, "e1", "register", 100, 100, 10, 10);
                await OpenBuildingMatch_InsertFootprintAsync(npgsqlConnection_Storage, Constants.TableName.EUBUCCO_Building2D, countyId.Value, datasetId_EUBUCCO.Value, "e2", "osm", 131, 100, 10, 10);
                await OpenBuildingMatch_InsertFootprintAsync(npgsqlConnection_Storage, Constants.TableName.OSM_Building2D, countyId.Value, datasetId_OSM.Value, "o1", "osm", 500, 500, 20, 10);

                PostgreSQLOpenBuildingMatchTask postgreSQLOpenBuildingMatchTask = new(gISPostgreSQLConverterManager);
                postgreSQLOpenBuildingMatchTask.PostgreSQLOpenBuildingMatchTaskOptions = new PostgreSQLOpenBuildingMatchTaskOptions() { CountyIds = [countyId.Value], DatasetKeys = ["eubucco", "osm"] };
                await OpenBuildingMatch_RunAsync(postgreSQLOpenBuildingMatchTask, true);

                // 1. BDOT10k and both datasets computed and stored.
                PostgreSQLOpenBuildingPlanningMeasureTask postgreSQLOpenBuildingPlanningMeasureTask = new(gISPostgreSQLConverterManager);
                postgreSQLOpenBuildingPlanningMeasureTask.PostgreSQLOpenBuildingPlanningMeasureTaskOptions = new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [countyId.Value], DatasetKeys = ["bdot10k", "eubucco", "osm"], CellSizes = [100], MinAreas = [0, 150] };
                await OpenBuildingPlanningMeasure_RunAsync(postgreSQLOpenBuildingPlanningMeasureTask, true);
                Assert.Equal(0, postgreSQLOpenBuildingPlanningMeasureTask.FailedGroupCount);
                // Three datasets at two minimum areas, one county part.
                Assert.Equal(6, postgreSQLOpenBuildingPlanningMeasureTask.CountyOpenBuildingPlanningMeasureResults.Count);

                OpenBuildingPlanningMeasurePostgreSQLConverter openBuildingPlanningMeasurePostgreSQLConverter = new(connectionData_Storage);

                List<OpenBuildingPlanningMeasureResult>? counties = await openBuildingPlanningMeasurePostgreSQLConverter.GetPlanningMeasureResultsAsync(null, [countyId.Value], PlanningMeasureUnitType.County);
                Assert.NotNull(counties);
                Assert.Equal(["bdot10k", "eubucco", "osm"], counties.Select(x => x.DatasetKey!));

                Assert.Equal(3L, counties[0].BuildingCount);
                Assert.Equal(400, counties[0].FootprintArea, 6);
                Assert.Equal(1L, counties[0].LoD2BuildingCount);
                Assert.Equal(100 * Math.Sqrt(2), counties[0].LoD2RoofArea, 6);
                Assert.Null(counties[0].DatasetId);
                Assert.NotNull(counties[0].ComputedAt);
                Assert.Equal(1.0, counties[0].Coverage, 6);

                Assert.Equal(2L, counties[1].BuildingCount);
                Assert.Equal(datasetId_EUBUCCO, counties[1].DatasetId);
                Assert.Equal(1L, counties[1].LoD2BuildingCount);
                Assert.Equal(100 * Math.Sqrt(2), counties[1].LoD2RoofArea, 6);
                Assert.Equal(21, counties[1].NearestMedian!.Value, 6);
                Assert.Equal(21, counties[1].NearestNonTouchingMedian!.Value, 6);

                Assert.Equal(1L, counties[2].BuildingCount);
                Assert.Equal(0L, counties[2].LoD2BuildingCount);

                List<OpenBuildingPlanningMeasureResult>? counties_MinArea = await openBuildingPlanningMeasurePostgreSQLConverter.GetPlanningMeasureResultsAsync(["bdot10k"], [countyId.Value], PlanningMeasureUnitType.County, minArea: 150);
                Assert.Equal(1L, Assert.Single(counties_MinArea!).BuildingCount);

                List<OpenBuildingPlanningMeasureResult>? cells = await openBuildingPlanningMeasurePostgreSQLConverter.GetPlanningMeasureResultsAsync(["bdot10k"], [countyId.Value], PlanningMeasureUnitType.GridCell, cellSize: 100);
                Assert.NotNull(cells);
                Assert.Equal(2, cells.Count);
                Assert.Equal(400, cells.Sum(x => x.FootprintArea), 6);

                List<OpenBuildingPlanningDifferenceResult>? differences = await openBuildingPlanningMeasurePostgreSQLConverter.GetPlanningDifferenceResultsAsync(["eubucco"], [countyId.Value], PlanningMeasureUnitType.County);
                Assert.Equal(-200, Assert.Single(differences!).AreaDifference, 6);

                // 2. EUBUCCO alone at one minimum area: every other row keeps its timestamp.
                string commandText_Others = $"SELECT string_agg(dataset_key || ':' || min_area || ':' || computed_at, ',' ORDER BY id) FROM {Constants.TableName.BuildingDatasetPlanningMeasure} WHERE county_id = {countyId.Value} AND NOT (dataset_key = 'eubucco' AND min_area = 0);";
                string? others = await ScalarAsync(npgsqlConnection_Storage, commandText_Others) as string;
                Assert.NotNull(others);
                string commandText_Count = $"SELECT count(*) FROM {Constants.TableName.BuildingDatasetPlanningMeasure} WHERE county_id = {countyId.Value};";
                object? count = await ScalarAsync(npgsqlConnection_Storage, commandText_Count);

                PostgreSQLOpenBuildingPlanningMeasureTask postgreSQLOpenBuildingPlanningMeasureTask_EUBUCCO = new(gISPostgreSQLConverterManager);
                postgreSQLOpenBuildingPlanningMeasureTask_EUBUCCO.PostgreSQLOpenBuildingPlanningMeasureTaskOptions = new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [countyId.Value], DatasetKeys = ["eubucco"], CellSizes = [100] };
                await OpenBuildingPlanningMeasure_RunAsync(postgreSQLOpenBuildingPlanningMeasureTask_EUBUCCO, true);

                Assert.Equal(others, await ScalarAsync(npgsqlConnection_Storage, commandText_Others) as string);
                Assert.Equal(count, await ScalarAsync(npgsqlConnection_Storage, commandText_Count));

                // 3. A run that does not persist writes nothing and returns its rows.
                PostgreSQLOpenBuildingPlanningMeasureTask postgreSQLOpenBuildingPlanningMeasureTask_NotPersisted = new(gISPostgreSQLConverterManager);
                postgreSQLOpenBuildingPlanningMeasureTask_NotPersisted.PostgreSQLOpenBuildingPlanningMeasureTaskOptions = new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [countyId.Value], DatasetKeys = ["bdot10k"], CellSizes = [250], Persist = false };
                await OpenBuildingPlanningMeasure_RunAsync(postgreSQLOpenBuildingPlanningMeasureTask_NotPersisted, true);

                Assert.Contains(postgreSQLOpenBuildingPlanningMeasureTask_NotPersisted.OpenBuildingPlanningMeasureResults, x => x.CellSize == 250);
                Assert.Equal(count, await ScalarAsync(npgsqlConnection_Storage, commandText_Count));
            }
            finally
            {
                if (countyId is int countyId_Temp)
                {
                    await ExecuteAsync(npgsqlConnection_Storage, string.Format(
                        CultureInfo.InvariantCulture,
                        "DROP TABLE IF EXISTS {0}_{2}; DROP TABLE IF EXISTS {1}_{2};",
                        Constants.TableName.BuildingDatasetPlanningMeasure,
                        Constants.TableName.Building,
                        countyId_Temp));
                }

                await OpenBuildingMatch_CleanupAsync(npgsqlConnection, npgsqlConnection_Storage, reference, [version], countyId);
            }
        }

        /// <summary>
        /// Starts a planning measure task, waits for it to stop and asserts it completed without an exception with the expected outcome.
        /// </summary>
        /// <param name="postgreSQLOpenBuildingPlanningMeasureTask">The task to run.</param>
        /// <param name="isSucceeded">The outcome the task must report.</param>
        /// <returns>A task that completes when the run has finished and its outcome has been asserted.</returns>
        private static async Task OpenBuildingPlanningMeasure_RunAsync(PostgreSQLOpenBuildingPlanningMeasureTask postgreSQLOpenBuildingPlanningMeasureTask, bool isSucceeded)
        {
            TaskCompletionSource<bool> taskCompletionSource = new();
            postgreSQLOpenBuildingPlanningMeasureTask.Stopped += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            postgreSQLOpenBuildingPlanningMeasureTask.Start();

            await taskCompletionSource.Task;

            Assert.Null(postgreSQLOpenBuildingPlanningMeasureTask.Exception);
            Assert.Equal(isSucceeded, postgreSQLOpenBuildingPlanningMeasureTask.IsSucceeded);
        }
    }
}
