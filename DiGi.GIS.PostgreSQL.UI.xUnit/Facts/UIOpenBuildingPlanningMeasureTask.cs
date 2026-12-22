using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.UI.Classes;
using DiGi.GIS.PostgreSQL.UI.Enums;
using DiGi.PostgreSQL.Classes;
using DiGi.UI.WPF.Interfaces;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the planning measure row is registered once, on the server side only (DiGi-Organization/DiGi.GIS.PostgreSQL#128).
        /// </summary>
        [Fact]
        public void VisualBackgroundTasks_UIOpenBuildingPlanningMeasureTask()
        {
            List<IVisualBackgroundTask>? visualBackgroundTasks_Server = Create.VisualBackgroundTasks(new GISPostgreSQLConverterManager(), null, null, Mode.Server);
            Assert.NotNull(visualBackgroundTasks_Server);

            IVisualBackgroundTask visualBackgroundTask = Assert.Single(visualBackgroundTasks_Server, x => x.TypeName == typeof(UIOpenBuildingPlanningMeasureTask).Name);
            Assert.Equal("Compute open building planning measures", visualBackgroundTask.Name);

            List<IVisualBackgroundTask>? visualBackgroundTasks_Client = Create.VisualBackgroundTasks(new GISPostgreSQLConverterManager(), null, null, Mode.Client);
            Assert.NotNull(visualBackgroundTasks_Client);
            Assert.DoesNotContain(visualBackgroundTasks_Client, x => x.TypeName == typeof(UIOpenBuildingPlanningMeasureTask).Name);
        }

        /// <summary>
        /// Verifies that the wrapper refuses options the dialog would have refused before the core task runs, and that with the dialog a manager without converters refuses before any window is asked for; no report is written.
        /// </summary>
        [Fact]
        public async Task UIOpenBuildingPlanningMeasureTask_RefusesBeforeTheRun()
        {
            string path_Report = Path.Combine(AppContext.BaseDirectory, "OpenBuilding_PlanningMeasure_Report.txt");
            if (File.Exists(path_Report))
            {
                File.Delete(path_Report);
            }

            PostgreSQLOpenBuildingPlanningMeasureTaskOptions[] optionsSets =
            [
                new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [1], DatasetKeys = ["ghs_obat"] },
                new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [1], MinAreas = [] },
                new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [1], CellSizes = [0] },
                new PostgreSQLOpenBuildingPlanningMeasureTaskOptions(),
            ];

            foreach (PostgreSQLOpenBuildingPlanningMeasureTaskOptions options in optionsSets)
            {
                Assert.NotNull(Query.OpenBuildingPlanningMeasureOptionsMessage(options));

                TestOpenBuildingPlanningMeasureTask task = new(new GISPostgreSQLConverterManager()) { PostgreSQLOpenBuildingPlanningMeasureTaskOptions = options, SkipOptionsDialog = true };

                Assert.False(await task.RunAsync(new Progress<long>(), CancellationToken.None));
                Assert.Equal(0L, task.RowCount);
            }

            Assert.Null(Query.OpenBuildingPlanningMeasureOptionsMessage(new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [1], CellSizes = [] }));

            TestOpenBuildingPlanningMeasureTask task_Dialog = new(new GISPostgreSQLConverterManager());
            Assert.False(await task_Dialog.RunAsync(new Progress<long>(), CancellationToken.None));

            Assert.False(File.Exists(path_Report));
        }

        /// <summary>
        /// Verifies the tray wrapper end to end on the throwaway test databases (DiGi-Organization/DiGi.GIS.PostgreSQL#128): a scratch county part with one BDOT10k building, computed for BDOT10k with the dialog skipped, stores its rows and writes a report with the county line. Everything written is removed in <c>finally</c>. Medium test (two live databases).
        /// </summary>
        [MediumSkippableFact]
        public async Task UIOpenBuildingPlanningMeasureTask_EndToEnd()
        {
            (ConnectionData connectionData_Main, PostgreSQLConfigurationFile configurationFile, _) = TestConnectionData_Main_Test();
            (ConnectionData connectionData_Storage, PostgreSQLConfigurationFile configurationFile_Storage, _) = TestConnectionData_Storage_Test();

            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();

            await using NpgsqlConnection? npgsqlConnection_Storage = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Storage);
            Assert.NotNull(npgsqlConnection_Storage);
            await npgsqlConnection_Storage.OpenAsync();

            GISPostgreSQLConverterManager gISPostgreSQLConverterManager = new();
            Assert.True(gISPostgreSQLConverterManager.Add(new OpenBuildingPostgreSQLConverter(connectionData_Storage), configurationFile_Storage));
            Assert.True(gISPostgreSQLConverterManager.Add(new OpenBuildingPlanningMeasurePostgreSQLConverter(connectionData_Storage), configurationFile_Storage));
            Assert.True(gISPostgreSQLConverterManager.Add(new BuildingPostgreSQLConverter(connectionData_Storage), configurationFile_Storage));
            Assert.True(gISPostgreSQLConverterManager.Add(new AdministrativeAreal2DPostgreSQLConverter(connectionData_Main), configurationFile));
            Assert.True(gISPostgreSQLConverterManager.Add(new Building2DPostgreSQLConverter(connectionData_Main), configurationFile));

            AdministrativeAreal2DPostgreSQLConverter? administrativeAreal2DPostgreSQLConverter = gISPostgreSQLConverterManager.GetPostgreSQLConverter<AdministrativeAreal2DPostgreSQLConverter>();
            Assert.NotNull(administrativeAreal2DPostgreSQLConverter);

            string reference_County = $"I128_PLANNING_MEASURE_{Guid.NewGuid():N}";
            string code = $"128{Guid.NewGuid():N}";
            string path_Report = Path.Combine(AppContext.BaseDirectory, "OpenBuilding_PlanningMeasure_Report.txt");

            const double x_Scratch = 99500;
            const double y_Scratch = 99500;

            int? countyId = null;

            try
            {
                AdministrativeAreal2D administrativeAreal2D = AdministrativeAreal2D_CountyPart(reference_County, code, "planning measure part", x_Scratch, y_Scratch, 1000);

                HashSet<int>? ids = await administrativeAreal2DPostgreSQLConverter.UpdateAsync([administrativeAreal2D]);
                Assert.NotNull(ids);
                Assert.Single(ids);

                countyId = await GetAdministrativeAreal2DIdAsync(npgsqlConnection, reference_County);

                PolygonalFace2D? polygonalFace2D = PolygonalFace2D_Square(x_Scratch + 100, y_Scratch + 100, 10);
                Assert.NotNull(polygonalFace2D);

                Assert.True(await new Building2DPostgreSQLConverter(connectionData_Main).CreateTableAsync());
                Assert.True(await PostgreSQL.Create.TableAsync_Building2D_Partition(npgsqlConnection, countyId.Value));

                GIS.Classes.Building2D building2D = new(Guid.NewGuid(), "i128-b1", polygonalFace2D, 1, null, null, []);
                await using (NpgsqlCommand npgsqlCommand = new($"INSERT INTO {PostgreSQL.Constants.TableName.Building2D} (county_id, reference, min_x, min_y, max_x, max_y, object) VALUES (@county_id, 'i128-b1', @min_x, @min_y, @max_x, @max_y, @object::jsonb);", npgsqlConnection))
                {
                    npgsqlCommand.Parameters.Add(new NpgsqlParameter("county_id", NpgsqlDbType.Integer) { Value = countyId.Value });
                    npgsqlCommand.Parameters.Add(new NpgsqlParameter("min_x", NpgsqlDbType.Double) { Value = x_Scratch + 100 });
                    npgsqlCommand.Parameters.Add(new NpgsqlParameter("min_y", NpgsqlDbType.Double) { Value = y_Scratch + 100 });
                    npgsqlCommand.Parameters.Add(new NpgsqlParameter("max_x", NpgsqlDbType.Double) { Value = x_Scratch + 110 });
                    npgsqlCommand.Parameters.Add(new NpgsqlParameter("max_y", NpgsqlDbType.Double) { Value = y_Scratch + 110 });
                    npgsqlCommand.Parameters.Add(new NpgsqlParameter("object", NpgsqlDbType.Text) { Value = building2D.ToJsonObject()?.ToJsonString() });
                    await npgsqlCommand.ExecuteNonQueryAsync();
                }

                TestOpenBuildingPlanningMeasureTask task = new(gISPostgreSQLConverterManager)
                {
                    PostgreSQLOpenBuildingPlanningMeasureTaskOptions = new PostgreSQLOpenBuildingPlanningMeasureTaskOptions() { CountyIds = [countyId.Value], DatasetKeys = ["bdot10k"], CellSizes = [1000] },
                    SkipOptionsDialog = true
                };

                Assert.True(await task.RunAsync(new Progress<long>(), CancellationToken.None));
                Assert.Equal(0, task.FailedGroupCount);
                Assert.Single(task.CountyOpenBuildingPlanningMeasureResults);

                await using (NpgsqlCommand npgsqlCommand = new($"SELECT count(*) FROM {PostgreSQL.Constants.TableName.BuildingDatasetPlanningMeasure} WHERE county_id = @county_id;", npgsqlConnection_Storage))
                {
                    npgsqlCommand.Parameters.Add(new NpgsqlParameter("county_id", NpgsqlDbType.Integer) { Value = countyId.Value });
                    Assert.Equal(task.RowCount, (long)(await npgsqlCommand.ExecuteScalarAsync() ?? 0L));
                }

                Assert.True(File.Exists(path_Report));
                string report = await File.ReadAllTextAsync(path_Report);
                Assert.Contains("Datasets: bdot10k", report, StringComparison.Ordinal);
                Assert.Contains("Results: stored", report, StringComparison.Ordinal);
                // A lone building 100 m inside the county, searching 500 m: a nearer neighbour may lie outside the scope, so it has no distance.
                Assert.Contains($"  {countyId.Value} | bdot10k | 0 | 1 | 100 | - | - | - | 0 | -", report, StringComparison.Ordinal);
                Assert.Contains("Succeeded: True", report, StringComparison.Ordinal);
            }
            finally
            {
                if (countyId is int countyId_Temp)
                {
                    await using (NpgsqlCommand npgsqlCommand_Storage = new($"DROP TABLE IF EXISTS {PostgreSQL.Constants.TableName.BuildingDatasetPlanningMeasure}_{countyId_Temp};", npgsqlConnection_Storage))
                    {
                        await npgsqlCommand_Storage.ExecuteNonQueryAsync();
                    }

                    await using (NpgsqlCommand npgsqlCommand_Main = new($"DROP TABLE IF EXISTS {PostgreSQL.Constants.TableName.Building2D}_{countyId_Temp};", npgsqlConnection))
                    {
                        await npgsqlCommand_Main.ExecuteNonQueryAsync();
                    }

                    await administrativeAreal2DPostgreSQLConverter.RemoveAsync([countyId_Temp]);
                }

                if (File.Exists(path_Report))
                {
                    File.Delete(path_Report);
                }
            }
        }

        /// <summary>
        /// The planning measure wrapper with its protected execution exposed, so a fact can run it and read the result.
        /// </summary>
        private sealed class TestOpenBuildingPlanningMeasureTask : UIOpenBuildingPlanningMeasureTask
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="TestOpenBuildingPlanningMeasureTask"/> class.
            /// </summary>
            /// <param name="gISPostgreSQLConverterManager">The manager holding the PostgreSQL converters.</param>
            public TestOpenBuildingPlanningMeasureTask(GISPostgreSQLConverterManager gISPostgreSQLConverterManager)
                : base(gISPostgreSQLConverterManager)
            {
            }

            /// <summary>
            /// Executes the task, exposing the execution the base class keeps protected.
            /// </summary>
            /// <param name="progress">The progress reporter.</param>
            /// <param name="cancellationToken">The cancellation token to monitor for cancellation requests.</param>
            /// <returns>A task representing the run; its result is the task's own.</returns>
            public Task<bool> RunAsync(IProgress<long> progress, CancellationToken cancellationToken)
            {
                return base.ExecuteAsync(progress, cancellationToken);
            }
        }
    }
}
