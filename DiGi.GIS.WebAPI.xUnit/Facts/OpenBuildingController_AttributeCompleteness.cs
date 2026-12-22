using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.WebAPI.Classes;
using DiGi.PostgreSQL.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The scratch county part of the attribute completeness round trip; no real county part of the throwaway test database uses it.
        /// </summary>
        private const int countyId_AttributeCompleteness = 990723;

        /// <summary>
        /// Walks the validation chain of the <c>attributecompleteness</c> route of <see cref="OpenBuildingController"/> (DiGi.GIS.PostgreSQL#160): every refusal is the guard under test, and a request that passes the guards is never a 400.
        /// <para>The route refuses a missing dataset key, an unknown one, a missing or empty county list - the converter would answer null for it, which must not read as a 404 - more counties than <see cref="Constants.OrtoDatas.MaximumSummaryCountyCount"/> and a negative timeout; a county list of exactly the cap and a zero timeout pass. Unlike <c>matchsummarybycountyids</c>, <c>ghs_obat</c> is served here: the route reads attributes, not footprints.</para>
        /// <para>The converter carries no connection data, so past the guards the route answers 404 (it cannot build a connection); no assertion depends on a database.</para>
        /// </summary>
        [Fact]
        public async Task OpenBuildingController_AttributeCompleteness_Validation()
        {
            string path = ConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                OpenBuildingController controller = new(gISWebAPIConfigurationFileWatcher, new PostgreSQL.Classes.OpenBuildingPostgreSQLConverter(null), new PostgreSQL.Classes.OpenBuildingPlanningMeasurePostgreSQLConverter(null));
                controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                // Dataset key: missing and unknown are refused before the county list is looked at.
                Assert.IsType<BadRequestObjectResult>(await controller.GetAttributeCompletenessAsync(null, [1]));
                Assert.IsType<BadRequestObjectResult>(await controller.GetAttributeCompletenessAsync("nonsense", [1]));

                // The attribute-only table is served by this route, unlike the match-summary routes.
                Assert.IsType<NotFoundResult>(await controller.GetAttributeCompletenessAsync("ghs_obat", [1]));

                // County list: missing and empty are refused (null would otherwise read as 404), the cap is inclusive.
                Assert.IsType<BadRequestObjectResult>(await controller.GetAttributeCompletenessAsync("eubucco", null));
                Assert.IsType<BadRequestObjectResult>(await controller.GetAttributeCompletenessAsync("eubucco", []));

                List<int> countyIds = [];
                for (int i = 1; i <= Constants.OrtoDatas.MaximumSummaryCountyCount; i++)
                {
                    countyIds.Add(i);
                }

                Assert.IsType<NotFoundResult>(await controller.GetAttributeCompletenessAsync("eubucco", countyIds));

                countyIds.Add(Constants.OrtoDatas.MaximumSummaryCountyCount + 1);
                Assert.IsType<BadRequestObjectResult>(await controller.GetAttributeCompletenessAsync("eubucco", countyIds));

                // Timeout: negative is refused, zero (no timeout) passes.
                Assert.IsType<BadRequestResult>(await controller.GetAttributeCompletenessAsync("eubucco", [1], -1));
                Assert.IsType<NotFoundResult>(await controller.GetAttributeCompletenessAsync("eubucco", [1], 0));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        /// <summary>
        /// A transient database failure on the attribute completeness route is a "retry can succeed" class, so it answers 503 with <c>Retry-After: 30</c> rather than the uniform 500 (DiGi.GIS.PostgreSQL#160).
        /// <para>Drives a real transient failure with no server: a dead loopback host makes the converter's OpenAsync throw a genuine NpgsqlException, which Npgsql classifies IsTransient = true.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task OpenBuildingController_AttributeCompleteness_TransientDatabaseFailure_Answers503()
        {
            string path = ConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                OpenBuildingController controller = new(gISWebAPIConfigurationFileWatcher, new PostgreSQL.Classes.OpenBuildingPostgreSQLConverter(new DiGi.PostgreSQL.Classes.ConnectionData("127.0.0.1", "user", "pass", "db", 1)), new PostgreSQL.Classes.OpenBuildingPlanningMeasurePostgreSQLConverter(null));
                controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                AssertTransient503(controller, await controller.GetAttributeCompletenessAsync("eubucco", [1]));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        /// <summary>
        /// Reads the attribute completeness of one county through <c>gis/openbuilding/attributecompleteness</c> on the throwaway Storage test database (DiGi.GIS.PostgreSQL#160): the wire body reads back as <see cref="OpenBuildingAttributeCompletenessResult"/>, one attribute of one row is counted as measured and the attributes the row does not carry are flagged with zero counts rather than dropped.
        /// <para>One hand-built building row of one release, written straight into the scratch county part: the <c>height</c> attribute reads 1 row, 1 not null, 1 measured, 0 estimated and 0 unknown, while <c>floors</c> is flagged with 0 not null and 0 measured. An empty county scope and the attribute-only <c>ghs_obat</c> table both answer <c>[]</c>, never 404. Everything written is removed before and after.</para>
        /// <para>Medium test (one live database server, the Storage test database). The figures describe the scratch row, not production.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task OpenBuildingController_AttributeCompleteness_RoundTrip()
        {
            (_, ConnectionData connectionData_Storage) = SolarRadiationTestConnectionDatas();

            string version = $"xunit-completeness-api-{Guid.NewGuid():N}";

            await using NpgsqlConnection? npgsqlConnection_Storage = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Storage);
            Assert.NotNull(npgsqlConnection_Storage);
            await npgsqlConnection_Storage.OpenAsync();

            await CleanupAttributeCompletenessScratchAsync(npgsqlConnection_Storage);

            string path = ConfigurationFilePath();
            try
            {
                Assert.True(await OpenBuildingPostgreSQLConverter.CreateTablesAsync(npgsqlConnection_Storage));

                int? datasetId = await OpenBuildingPostgreSQLConverter.UpsertReleaseAsync(npgsqlConnection_Storage, new BuildingDatasetRelease("eubucco", version, DateTime.Today));
                Assert.NotNull(datasetId);

                await ExecuteSolarRadiationAsync(npgsqlConnection_Storage, PostgreSQL.Query.PartitionCommandText(PostgreSQL.Constants.TableName.EUBUCCO_Building2D, countyId_AttributeCompleteness));

                // The two JSON bodies are built as nodes, so no quote of the statement needs manual escaping.
                System.Text.Json.Nodes.JsonObject provenance = new() { ["geometry_source"] = "gov-poland-xunit" };
                System.Text.Json.Nodes.JsonObject objectNode = new()
                {
                    ["SourceId"] = "xunit-api-1",
                    ["SourceSrid"] = 2180,
                    ["Attributes"] = new System.Text.Json.Nodes.JsonObject { ["height"] = 10.5, ["height_source"] = "gov-poland" },
                };

                await ExecuteSolarRadiationAsync(npgsqlConnection_Storage, $"INSERT INTO {PostgreSQL.Constants.TableName.EUBUCCO_Building2D}_{countyId_AttributeCompleteness} (county_id, dataset_id, source_id, provenance, primary_source, min_x, min_y, max_x, max_y, object) VALUES ({countyId_AttributeCompleteness}, {datasetId.Value}, 'xunit-api-1', '{provenance.ToJsonString()}'::jsonb, 'register', 100, 100, 101, 101, '{objectNode.ToJsonString()}'::jsonb);");

                OpenBuildingPostgreSQLConverter openBuildingPostgreSQLConverter = new(connectionData_Storage);

                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                OpenBuildingController controller = new(gISWebAPIConfigurationFileWatcher, openBuildingPostgreSQLConverter, new PostgreSQL.Classes.OpenBuildingPlanningMeasurePostgreSQLConverter(null));
                controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                // The scratch county part: read back through the wire body.
                ContentResult contentResult = Assert.IsType<ContentResult>(await controller.GetAttributeCompletenessAsync("eubucco", [countyId_AttributeCompleteness]));
                Assert.Equal("application/json", contentResult.ContentType);

                List<OpenBuildingAttributeCompletenessResult>? openBuildingAttributeCompletenessResults = Core.Convert.ToDiGi<OpenBuildingAttributeCompletenessResult>(contentResult.Content);
                Assert.NotNull(openBuildingAttributeCompletenessResults);

                OpenBuildingAttributeCompletenessResult? heightRow = null;
                OpenBuildingAttributeCompletenessResult? floorsRow = null;
                foreach (OpenBuildingAttributeCompletenessResult openBuildingAttributeCompletenessResult in openBuildingAttributeCompletenessResults)
                {
                    if (openBuildingAttributeCompletenessResult.AttributeKey == "height" && openBuildingAttributeCompletenessResult.PrimarySource == "register")
                    {
                        heightRow = openBuildingAttributeCompletenessResult;
                    }

                    if (openBuildingAttributeCompletenessResult.AttributeKey == "floors" && openBuildingAttributeCompletenessResult.PrimarySource == "register")
                    {
                        floorsRow = openBuildingAttributeCompletenessResult;
                    }
                }

                // The one attribute the row carries: one row, one value, measured.
                Assert.NotNull(heightRow);
                Assert.Equal(PostgreSQL.Constants.OpenBuildingAttributeRole.Height, heightRow.AttributeRole);
                Assert.Equal(1L, heightRow.RowCount);
                Assert.Equal(1L, heightRow.NonNullCount);
                Assert.Equal(1L, heightRow.MeasuredCount);
                Assert.Equal(0L, heightRow.EstimatedCount);
                Assert.Equal(0L, heightRow.UnknownCount);

                // The attribute the row does not carry: flagged, with zero counts, not dropped.
                Assert.NotNull(floorsRow);
                Assert.Equal(0L, floorsRow.NonNullCount);
                Assert.Equal(0L, floorsRow.MeasuredCount);

                // An empty county scope and the attribute-only table both answer an empty list, never 404.
                Assert.Equal("[]", Assert.IsType<ContentResult>(await controller.GetAttributeCompletenessAsync("eubucco", [int.MaxValue])).Content);
                Assert.Equal("[]", Assert.IsType<ContentResult>(await controller.GetAttributeCompletenessAsync("ghs_obat", [countyId_AttributeCompleteness])).Content);
            }
            finally
            {
                System.IO.File.Delete(path);
                await CleanupAttributeCompletenessScratchAsync(npgsqlConnection_Storage);
            }
        }

        /// <summary>
        /// Removes the scratch building partition and the scratch register rows of the attribute completeness round trip from the Storage test database. Called before seeding and again in <c>finally</c>.
        /// </summary>
        /// <param name="npgsqlConnection_Storage">The open connection to the throwaway storage test database.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private static async Task CleanupAttributeCompletenessScratchAsync(NpgsqlConnection npgsqlConnection_Storage)
        {
            await ExecuteSolarRadiationAsync(npgsqlConnection_Storage, $"DROP TABLE IF EXISTS {PostgreSQL.Constants.TableName.EUBUCCO_Building2D}_{countyId_AttributeCompleteness};");

            await ExecuteSolarRadiationAsync(npgsqlConnection_Storage, $"DO $$ BEGIN IF to_regclass('{PostgreSQL.Constants.TableName.BuildingDataset}') IS NOT NULL THEN DELETE FROM {PostgreSQL.Constants.TableName.BuildingDataset} WHERE version LIKE 'xunit-completeness-api-%'; END IF; END $$;");
        }
    }
}