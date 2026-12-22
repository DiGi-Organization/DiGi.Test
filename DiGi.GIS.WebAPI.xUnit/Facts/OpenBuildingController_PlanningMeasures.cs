using DiGi.GIS.PostgreSQL.Enums;
using DiGi.GIS.WebAPI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Walks the validation chain of the <c>planningmeasures</c> and <c>planningdifferences</c> routes of <see cref="OpenBuildingController"/> (DiGi.GIS.WebAPI#109): every refusal is the guard under test, and a request that passes the guards is never a 400.
        /// <para>Both refuse a missing or unknown dataset key, <c>ghs_obat</c>, a missing or empty county list, more counties than <see cref="Constants.PlanningMeasure.MaximumCountyCount"/> (or than <see cref="Constants.PlanningMeasure.MaximumFineGridCountyCount"/> for a fine grid), a missing, undefined or unknown unit type, a grid without a cell size or with one no run computes by default, a cell size on an administrative level, a negative or non-finite minimum area and a negative timeout. <c>planningmeasures</c> serves <c>bdot10k</c>, which <c>planningdifferences</c> refuses as the reference itself; the latter also refuses a negative or non-finite threshold.</para>
        /// <para>The converter carries no connection data, so past the guards both routes answer 404 (the measure table cannot be read); no assertion depends on a database.</para>
        /// </summary>
        [Fact]
        public async Task OpenBuildingController_PlanningMeasures_Validation()
        {
            string path = ConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                OpenBuildingController controller = new(gISWebAPIConfigurationFileWatcher, new PostgreSQL.Classes.OpenBuildingPostgreSQLConverter(null), new PostgreSQL.Classes.OpenBuildingPlanningMeasurePostgreSQLConverter(null));
                controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                // Dataset key: missing, unknown and the attribute-only table are refused.
                foreach (string? datasetKey in new string?[] { null, "", "nonsense", "ghs_obat" })
                {
                    Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync(datasetKey, [1], PlanningMeasureUnitType.County));
                    Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync(datasetKey, [1], PlanningMeasureUnitType.County));
                }

                // BDOT10k is measured, but not compared with itself. Case and surrounding space are ignored.
                Assert.IsType<NotFoundResult>(await controller.GetPlanningMeasuresAsync("bdot10k", [1], PlanningMeasureUnitType.County));
                Assert.IsType<NotFoundResult>(await controller.GetPlanningMeasuresAsync(" BDOT10K ", [1], PlanningMeasureUnitType.County));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync("bdot10k", [1], PlanningMeasureUnitType.County));
                Assert.IsType<NotFoundResult>(await controller.GetPlanningDifferencesAsync("Eubucco", [1], PlanningMeasureUnitType.County));

                // County list: missing and empty are refused, the cap is inclusive.
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", null, PlanningMeasureUnitType.County));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [], PlanningMeasureUnitType.County));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync("eubucco", [], PlanningMeasureUnitType.County));

                List<int> countyIds = [];
                for (int i = 1; i <= Constants.PlanningMeasure.MaximumCountyCount; i++)
                {
                    countyIds.Add(i);
                }

                Assert.IsType<NotFoundResult>(await controller.GetPlanningMeasuresAsync("eubucco", countyIds, PlanningMeasureUnitType.County));

                countyIds.Add(Constants.PlanningMeasure.MaximumCountyCount + 1);
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", countyIds, PlanningMeasureUnitType.County));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync("eubucco", countyIds, PlanningMeasureUnitType.County));

                // Unit type: omitted, Undefined and a value outside the enum.
                foreach (PlanningMeasureUnitType? unitType in new PlanningMeasureUnitType?[] { null, PlanningMeasureUnitType.Undefined, (PlanningMeasureUnitType)4 })
                {
                    Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], unitType));
                    Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync("eubucco", [1], unitType));
                }

                // Grid size: required and supported for a grid, refused elsewhere.
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.GridCell));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.GridCell, 0));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.GridCell, 300));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync("eubucco", [1], PlanningMeasureUnitType.GridCell, 300));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.Municipality, 1000));
                foreach (int cellSize in new int[] { 100, 250, 500, 1000 })
                {
                    Assert.IsType<NotFoundResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.GridCell, cellSize));
                }

                // A fine grid names fewer county parts: the cap is inclusive, and coarse grids and administrative levels keep the larger one.
                List<int> countyIds_Fine = [];
                for (int i = 1; i <= Constants.PlanningMeasure.MaximumFineGridCountyCount; i++)
                {
                    countyIds_Fine.Add(i);
                }

                Assert.IsType<NotFoundResult>(await controller.GetPlanningMeasuresAsync("eubucco", countyIds_Fine, PlanningMeasureUnitType.GridCell, 100));
                countyIds_Fine.Add(Constants.PlanningMeasure.MaximumFineGridCountyCount + 1);
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", countyIds_Fine, PlanningMeasureUnitType.GridCell, 100));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", countyIds_Fine, PlanningMeasureUnitType.GridCell, 250));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync("eubucco", countyIds_Fine, PlanningMeasureUnitType.GridCell, 100));
                Assert.IsType<NotFoundResult>(await controller.GetPlanningMeasuresAsync("eubucco", countyIds_Fine, PlanningMeasureUnitType.GridCell, 500));
                Assert.IsType<NotFoundResult>(await controller.GetPlanningMeasuresAsync("eubucco", countyIds_Fine, PlanningMeasureUnitType.Municipality));

                // Minimum area and thresholds: finite and not negative.
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.County, minArea: -1));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.County, minArea: double.PositiveInfinity));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.County, minArea: double.NaN));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync("eubucco", [1], PlanningMeasureUnitType.County, relativeThreshold: -0.1));
                Assert.IsType<BadRequestObjectResult>(await controller.GetPlanningDifferencesAsync("eubucco", [1], PlanningMeasureUnitType.County, shareThreshold: double.NaN));
                Assert.IsType<NotFoundResult>(await controller.GetPlanningDifferencesAsync("eubucco", [1], PlanningMeasureUnitType.County, minArea: 0, relativeThreshold: 0, shareThreshold: 0));

                // Timeout: negative is refused, zero (no timeout) passes.
                Assert.IsType<BadRequestResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.County, commandTimeout: -1));
                Assert.IsType<BadRequestResult>(await controller.GetPlanningDifferencesAsync("eubucco", [1], PlanningMeasureUnitType.County, commandTimeout: -1));
                Assert.IsType<NotFoundResult>(await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.County, commandTimeout: 0));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        /// <summary>
        /// A transient database failure on either planning measure route is a "retry can succeed" class, so it answers 503 with <c>Retry-After: 30</c> rather than the uniform 500 or an empty result (DiGi.GIS.WebAPI#109).
        /// <para>Drives a real transient failure with no server: a dead loopback host makes the converter's OpenAsync throw a genuine NpgsqlException, which Npgsql classifies IsTransient = true.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task OpenBuildingController_PlanningMeasures_TransientDatabaseFailure_Answers503()
        {
            string path = ConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                DiGi.PostgreSQL.Classes.ConnectionData connectionData = new("127.0.0.1", "user", "pass", "db", 1);
                OpenBuildingController controller = new(gISWebAPIConfigurationFileWatcher, new PostgreSQL.Classes.OpenBuildingPostgreSQLConverter(connectionData), new PostgreSQL.Classes.OpenBuildingPlanningMeasurePostgreSQLConverter(connectionData));
                controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                AssertTransient503(controller, await controller.GetPlanningMeasuresAsync("eubucco", [1], PlanningMeasureUnitType.County));
                AssertTransient503(controller, await controller.GetPlanningDifferencesAsync("eubucco", [1], PlanningMeasureUnitType.County));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }
    }
}
