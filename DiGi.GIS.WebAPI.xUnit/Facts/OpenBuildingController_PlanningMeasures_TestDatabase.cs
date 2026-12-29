using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Enums;
using DiGi.GIS.WebAPI.Classes;
using DiGi.PostgreSQL.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The scratch county part of the planning measure round trip; no real county part of the throwaway test database uses it.
        /// </summary>
        private const int countyId_PlanningMeasure = 990724;

        /// <summary>
        /// Reads one county part with stored measures through <c>gis/openbuilding/planningmeasures</c> and <c>planningdifferences</c> on the throwaway Storage test database (DiGi.GIS.WebAPI#109): the wire bodies read back as <see cref="OpenBuildingPlanningMeasureResult"/> and <see cref="OpenBuildingPlanningDifferenceResult"/>, one request holds one dataset, level, cell size and minimum area, and the built-up area of a municipality equals the one the converter reads (DiGi.GIS.PostgreSQL#128).
        /// <para>Hand-built rows written through <c>ReplaceAsync</c> into the scratch county part: a municipality and two 1 km cells of BDOT10k and of EUBUCCO, one cell differing enough to be significant, and a second minimum area of EUBUCCO. A county part holding nothing answers <c>[]</c>. The scratch partition is dropped before and after.</para>
        /// <para>Medium test (one live database server, the Storage test database). The figures describe the scratch rows, not production.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task OpenBuildingController_PlanningMeasures_RoundTrip()
        {
            (_, ConnectionData connectionData_Storage) = SolarRadiationTestConnectionDatas();

            await using NpgsqlConnection? npgsqlConnection_Storage = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Storage);
            Assert.NotNull(npgsqlConnection_Storage);
            await npgsqlConnection_Storage.OpenAsync();

            string commandText_Drop = $"DROP TABLE IF EXISTS {PostgreSQL.Constants.TableName.BuildingDatasetPlanningMeasure}_{countyId_PlanningMeasure};";
            await ExecuteSolarRadiationAsync(npgsqlConnection_Storage, commandText_Drop);

            static OpenBuildingPlanningMeasureResult Row(string datasetKey, PlanningMeasureUnitType unitType, int? unitId, int? cellX, double footprintArea, double minArea = 0)
            {
                bool isCell = unitType == PlanningMeasureUnitType.GridCell;
                return new OpenBuildingPlanningMeasureResult(countyId_PlanningMeasure, datasetKey, null, unitType, unitId, isCell ? 1000 : null, cellX, isCell ? 500 : null, minArea, 500, 1000000, 1, 10, footprintArea, 10, 1, 0, 2, 3.5, 1.0, 20.0, 4.0, [2, 1, 1, 2, 3, 0, 0, 0, 0, 0, 1], 4, 400, 520);
            }

            string path = ConfigurationFilePath();
            try
            {
                OpenBuildingPlanningMeasurePostgreSQLConverter openBuildingPlanningMeasurePostgreSQLConverter = new(connectionData_Storage);

                Assert.Equal(3L, await openBuildingPlanningMeasurePostgreSQLConverter.ReplaceAsync("bdot10k", [countyId_PlanningMeasure], 0, [Row("bdot10k", PlanningMeasureUnitType.Municipality, 7, null, 30000), Row("bdot10k", PlanningMeasureUnitType.GridCell, null, 600, 20000), Row("bdot10k", PlanningMeasureUnitType.GridCell, null, 601, 10000)]));
                Assert.Equal(3L, await openBuildingPlanningMeasurePostgreSQLConverter.ReplaceAsync("eubucco", [countyId_PlanningMeasure], 0, [Row("eubucco", PlanningMeasureUnitType.Municipality, 7, null, 45000), Row("eubucco", PlanningMeasureUnitType.GridCell, null, 600, 35000), Row("eubucco", PlanningMeasureUnitType.GridCell, null, 601, 10000)]));
                Assert.Equal(1L, await openBuildingPlanningMeasurePostgreSQLConverter.ReplaceAsync("eubucco", [countyId_PlanningMeasure], 25, [Row("eubucco", PlanningMeasureUnitType.Municipality, 7, null, 44000, 25)]));

                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                OpenBuildingController controller = new(gISWebAPIConfigurationFileWatcher, new OpenBuildingPostgreSQLConverter(connectionData_Storage), openBuildingPlanningMeasurePostgreSQLConverter);
                controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                // The grid: one dataset, both cells, read back through the wire body.
                ContentResult contentResult = Assert.IsType<ContentResult>(await controller.GetPlanningMeasuresAsync("EUBUCCO", [countyId_PlanningMeasure], PlanningMeasureUnitType.GridCell, 1000, commandTimeout: 30));
                Assert.Equal("application/json", contentResult.ContentType);

                List<OpenBuildingPlanningMeasureResult>? openBuildingPlanningMeasureResults = Core.Convert.ToDiGi<OpenBuildingPlanningMeasureResult>(contentResult.Content);
                Assert.NotNull(openBuildingPlanningMeasureResults);
                Assert.Equal(new int?[] { 600, 601 }, openBuildingPlanningMeasureResults.Select(x => x.CellX));
                Assert.All(openBuildingPlanningMeasureResults, x => Assert.Equal("eubucco", x.DatasetKey));
                Assert.Equal(35000, openBuildingPlanningMeasureResults[0].FootprintArea);
                Assert.Equal(3.5, openBuildingPlanningMeasureResults[0].NearestMedian);
                Assert.Equal(520, openBuildingPlanningMeasureResults[0].LoD2RoofArea);
                Assert.Equal(11, openBuildingPlanningMeasureResults[0].NearestHistogram!.Count);
                Assert.NotNull(openBuildingPlanningMeasureResults[0].ComputedAt);

                // The municipality: the built-up area of the route is the one of the converter read, per minimum area.
                foreach ((double minArea, double footprintArea) in new (double, double)[] { (0, 45000), (25, 44000) })
                {
                    OpenBuildingPlanningMeasureResult openBuildingPlanningMeasureResult_Route = Assert.Single(Core.Convert.ToDiGi<OpenBuildingPlanningMeasureResult>(Assert.IsType<ContentResult>(await controller.GetPlanningMeasuresAsync("eubucco", [countyId_PlanningMeasure], PlanningMeasureUnitType.Municipality, minArea: minArea, commandTimeout: 30)).Content)!);
                    OpenBuildingPlanningMeasureResult openBuildingPlanningMeasureResult_Converter = Assert.Single((await openBuildingPlanningMeasurePostgreSQLConverter.GetPlanningMeasureResultsAsync(["eubucco"], [countyId_PlanningMeasure], PlanningMeasureUnitType.Municipality, minArea: minArea))!);
                    Assert.Equal(footprintArea, openBuildingPlanningMeasureResult_Route.FootprintArea);
                    Assert.Equal(openBuildingPlanningMeasureResult_Converter.FootprintArea, openBuildingPlanningMeasureResult_Route.FootprintArea);
                    Assert.Equal(7, openBuildingPlanningMeasureResult_Route.UnitId);
                }

                // The differences: BDOT10k joins by itself, and the thresholds are applied on reading.
                List<OpenBuildingPlanningDifferenceResult>? openBuildingPlanningDifferenceResults = Core.Convert.ToDiGi<OpenBuildingPlanningDifferenceResult>(Assert.IsType<ContentResult>(await controller.GetPlanningDifferencesAsync("eubucco", [countyId_PlanningMeasure], PlanningMeasureUnitType.GridCell, 1000, commandTimeout: 30)).Content);
                Assert.NotNull(openBuildingPlanningDifferenceResults);
                Assert.Equal(new double[] { 15000, 0 }, openBuildingPlanningDifferenceResults.Select(x => x.AreaDifference));
                Assert.Equal(new bool[] { true, false }, openBuildingPlanningDifferenceResults.Select(x => x.IsSignificant));
                Assert.Equal(20000, openBuildingPlanningDifferenceResults[0].BDOT!.FootprintArea);
                Assert.Equal(35000, openBuildingPlanningDifferenceResults[0].Dataset!.FootprintArea);

                openBuildingPlanningDifferenceResults = Core.Convert.ToDiGi<OpenBuildingPlanningDifferenceResult>(Assert.IsType<ContentResult>(await controller.GetPlanningDifferencesAsync("eubucco", [countyId_PlanningMeasure], PlanningMeasureUnitType.GridCell, 1000, relativeThreshold: 1, commandTimeout: 30)).Content);
                Assert.All(openBuildingPlanningDifferenceResults!, x => Assert.False(x.IsSignificant));

                // A county part, a cell size or a dataset without rows reads as an empty list, never as 404.
                Assert.Equal("[]", Assert.IsType<ContentResult>(await controller.GetPlanningMeasuresAsync("eubucco", [countyId_PlanningMeasure + 1], PlanningMeasureUnitType.Municipality, commandTimeout: 30)).Content);
                Assert.Equal("[]", Assert.IsType<ContentResult>(await controller.GetPlanningMeasuresAsync("eubucco", [countyId_PlanningMeasure], PlanningMeasureUnitType.GridCell, 100, commandTimeout: 30)).Content);
                Assert.Equal("[]", Assert.IsType<ContentResult>(await controller.GetPlanningDifferencesAsync("osm", [countyId_PlanningMeasure], PlanningMeasureUnitType.Municipality, commandTimeout: 30)).Content);
            }
            finally
            {
                System.IO.File.Delete(path);
                await ExecuteSolarRadiationAsync(npgsqlConnection_Storage, commandText_Drop);
            }
        }
    }
}
