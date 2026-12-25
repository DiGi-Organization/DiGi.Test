using DiGi.GIS.Enums;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.WebAPI.Classes;
using DiGi.PostgreSQL.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        private const int countyId_GeometrySource = 990410;
        private const int countyId_GeometrySource_Sibling = 990411;
        private const int countyId_GeometrySource_Unknown = 990412;

        /// <summary>
        /// Verifies that <see cref="Create.Building2DGeometrySourceCountResults"/> gives one result per county part, counts every source by name, zero included, keeps the rows without one apart and survives serialization (DiGi-Organization/DiGi.GIS.WebAPI#110).
        /// </summary>
        [Fact]
        public void Building2DGeometrySourceCountResults()
        {
            Assert.Null(((IEnumerable<Building2DGeometrySourceSummaryResult>?)null).Building2DGeometrySourceCountResults());
            Assert.Empty(new List<Building2DGeometrySourceSummaryResult>().Building2DGeometrySourceCountResults()!);

            List<Building2DGeometrySourceSummaryResult> building2DGeometrySourceSummaryResults =
            [
                new(9, BuildingGeometrySource.Orthophoto, 5),
                new(3, BuildingGeometrySource.Undefined, 2),
                new(3, BuildingGeometrySource.EGiB, 7),
                new(3, (BuildingGeometrySource)99, 1),
            ];

            List<Building2DGeometrySourceCountResult>? building2DGeometrySourceCountResults = building2DGeometrySourceSummaryResults.Building2DGeometrySourceCountResults();
            Assert.NotNull(building2DGeometrySourceCountResults);
            Assert.Equal([3, 9], building2DGeometrySourceCountResults.Select(x => x.CountyId));

            Building2DGeometrySourceCountResult building2DGeometrySourceCountResult = building2DGeometrySourceCountResults[0];
            Assert.Equal(2, building2DGeometrySourceCountResult.NotLoadedCount);
            Assert.Equal(7, building2DGeometrySourceCountResult.Counts[nameof(BuildingGeometrySource.EGiB)]);
            Assert.Equal(0, building2DGeometrySourceCountResult.Counts[nameof(BuildingGeometrySource.Orthophoto)]);
            Assert.Equal(1, building2DGeometrySourceCountResult.Counts["99"]);
            Assert.False(building2DGeometrySourceCountResult.Counts.ContainsKey(nameof(BuildingGeometrySource.Undefined)));
            Assert.Equal(Enum.GetValues<BuildingGeometrySource>().Length, building2DGeometrySourceCountResult.Counts.Count);
            Assert.Equal(10, building2DGeometrySourceCountResult.Counts.Values.Sum() + building2DGeometrySourceCountResult.NotLoadedCount);

            Core.xUnit.Query.SerializationCheck(building2DGeometrySourceCountResult);

            List<Building2DGeometrySourceCountResult>? building2DGeometrySourceCountResults_Read = Core.Convert.ToDiGi<Building2DGeometrySourceCountResult>(Core.Convert.ToSystem_String(building2DGeometrySourceCountResults));
            Assert.NotNull(building2DGeometrySourceCountResults_Read);
            Assert.Equal(building2DGeometrySourceCountResult.Counts, building2DGeometrySourceCountResults_Read[0].Counts);
            Assert.Equal(building2DGeometrySourceCountResult.NotLoadedCount, building2DGeometrySourceCountResults_Read[0].NotLoadedCount);
            Assert.Equal(9, building2DGeometrySourceCountResults_Read[1].CountyId);
        }

        /// <summary>
        /// Verifies that <see cref="Building2DController.GetGeometrySourceSummariesByCountyIdsAsync"/> answers 400 for an empty, unbounded or invalid list, and 500, not an empty list, when the counts cannot be read.
        /// </summary>
        [Fact]
        public async Task Building2DController_GetGeometrySourceSummariesByCountyIds_Rejected()
        {
            string path = ConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                Building2DController building2DController = new(gISWebAPIConfigurationFileWatcher, new Building2DPostgreSQLConverter(null), new AdministrativeAreal2DPostgreSQLConverter(null));

                Assert.IsType<BadRequestResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync(null));
                Assert.IsType<BadRequestResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync([]));
                Assert.IsType<BadRequestResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync([5, 0]));
                Assert.IsType<BadRequestResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync([5], -1));
                Assert.IsType<BadRequestResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync([.. Enumerable.Range(1, Constants.Building2D.MaximumGeometrySourceCountCountyCount + 1)]));

                ObjectResult objectResult = Assert.IsType<ObjectResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync([5]));
                Assert.Equal(500, objectResult.StatusCode);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        /// <summary>
        /// Verifies <see cref="Building2DController.GetGeometrySourceSummariesByCountyIdsAsync"/> over stored rows: an unknown county part is an empty list, and a part with values is counted apart from its sibling.
        /// <para>Needs the throwaway test databases.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task Building2DController_GetGeometrySourceSummariesByCountyIds_TestDatabase()
        {
            (ConnectionData connectionData_Main, _) = SolarRadiationTestConnectionDatas();

            string path = ConfigurationFilePath();
            await CleanupGeometrySourceScratchAsync(connectionData_Main);
            try
            {
                await using (NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main))
                {
                    Assert.NotNull(npgsqlConnection);
                    await npgsqlConnection.OpenAsync();

                    Assert.True(await PostgreSQL.Create.TableAsync_Building2D(npgsqlConnection));
                    Assert.True(await PostgreSQL.Create.TableAsync_Building2D_Partition(npgsqlConnection, countyId_GeometrySource));
                    Assert.True(await PostgreSQL.Create.TableAsync_Building2D_Partition(npgsqlConnection, countyId_GeometrySource_Sibling));
                    await ExecuteSolarRadiationAsync(npgsqlConnection, $@"
                        INSERT INTO {PostgreSQL.Constants.TableName.Building2D} (county_id, reference, geometry_source) VALUES
                            ({countyId_GeometrySource}, 'XUNIT-110-A', {(int)BuildingGeometrySource.EGiB}),
                            ({countyId_GeometrySource}, 'XUNIT-110-B', {(int)BuildingGeometrySource.EGiB}),
                            ({countyId_GeometrySource}, 'XUNIT-110-C', {(int)BuildingGeometrySource.FieldSurvey}),
                            ({countyId_GeometrySource}, 'XUNIT-110-D', NULL),
                            ({countyId_GeometrySource_Sibling}, 'XUNIT-110-A', NULL);");
                }

                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                Building2DController building2DController = new(gISWebAPIConfigurationFileWatcher, new Building2DPostgreSQLConverter(connectionData_Main), new AdministrativeAreal2DPostgreSQLConverter(connectionData_Main))
                {
                    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
                };

                ContentResult contentResult_Unknown = Assert.IsType<ContentResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync([countyId_GeometrySource_Unknown]));
                Assert.Equal("[]", contentResult_Unknown.Content);

                ContentResult contentResult = Assert.IsType<ContentResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync([countyId_GeometrySource, countyId_GeometrySource_Unknown]));
                Assert.Equal("application/json", contentResult.ContentType);

                // The names are what a consumer without the enum reads.
                JsonObject jsonObject = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(JsonNode.Parse(contentResult.Content!))));
                Assert.Equal(countyId_GeometrySource, jsonObject["CountyId"]!.GetValue<int>());
                Assert.Equal(1, jsonObject["NotLoadedCount"]!.GetValue<long>());
                Assert.Equal(2, jsonObject["Counts"]!["EGiB"]!.GetValue<long>());
                Assert.Equal(1, jsonObject["Counts"]!["FieldSurvey"]!.GetValue<long>());
                Assert.Equal(0, jsonObject["Counts"]!["Orthophoto"]!.GetValue<long>());

                ContentResult contentResult_Both = Assert.IsType<ContentResult>(await building2DController.GetGeometrySourceSummariesByCountyIdsAsync([countyId_GeometrySource_Sibling, countyId_GeometrySource]));
                List<Building2DGeometrySourceCountResult>? building2DGeometrySourceCountResults = Core.Convert.ToDiGi<Building2DGeometrySourceCountResult>(contentResult_Both.Content);
                Assert.NotNull(building2DGeometrySourceCountResults);
                Assert.Equal([(countyId_GeometrySource, 4L), (countyId_GeometrySource_Sibling, 1L)], building2DGeometrySourceCountResults.Select(x => (x.CountyId, x.Counts.Values.Sum() + x.NotLoadedCount)));
            }
            finally
            {
                System.IO.File.Delete(path);
                await CleanupGeometrySourceScratchAsync(connectionData_Main);
            }
        }

        private static async Task CleanupGeometrySourceScratchAsync(ConnectionData connectionData_Main)
        {
            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();
            foreach (int countyId in new int[] { countyId_GeometrySource, countyId_GeometrySource_Sibling })
            {
                await ExecuteSolarRadiationAsync(npgsqlConnection, $"DROP TABLE IF EXISTS {PostgreSQL.Constants.TableName.Building2D}_{countyId};");
            }
        }
    }
}
