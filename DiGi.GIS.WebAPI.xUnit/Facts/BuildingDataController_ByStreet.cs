using DiGi.GIS.WebAPI.Classes;
using DiGi.PostgreSQL.Table.Classes;
using DiGi.PostgreSQL.Table.Enums;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Pins the route of <c>gis/buildingdata/bystreet</c> and verifies it refuses every bad caller value before a connection is opened: no body, a negative timeout, a limit outside 0-1000, a non-positive county id, a SIMC without a county id, and a street given neither as text nor as SIMC (a blank or letterless text included).
        /// </summary>
        [Fact]
        public async Task BuildingDataController_ByStreet_Guards_AnswerBeforeTheDatabase()
        {
            Assert.Equal("gis/buildingdata/bystreet", DiGi.WebAPI.Query.Path<BuildingDataController>(nameof(BuildingDataController.GetByStreetAsync)));

            string path = ConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                BuildingDataController controller = new(
                    gISWebAPIConfigurationFileWatcher,
                    new PostgreSQL.Classes.BuildingDataPostgreSQLConverter(null),
                    new PostgreSQL.Classes.Building2DPostgreSQLConverter(null),
                    new PostgreSQL.Classes.AdministrativeAreal2DPostgreSQLConverter(null),
                    new PostgreSQL.Classes.AddressPointPostgreSQLConverter(null));

                Assert.IsType<BadRequestResult>(await controller.GetByStreetAsync(null));
                Assert.IsType<BadRequestResult>(await controller.GetByStreetAsync(new BuildingDataByStreetParameter() { Text = "Korfantego" }, -1));

                List<BuildingDataByStreetParameter> buildingDataByStreetParameters =
                [
                    new() { Text = "Korfantego", Limit = -1 },
                    new() { Text = "Korfantego", Limit = 1001 },
                    new() { Text = "Korfantego", CountyId = 0 },
                    new() { SIMC = "0918123", ULIC = "09357" },
                    new() { ULIC = "09357", CountyId = 55417 },
                    new() { Text = " " },
                    new() { Text = "!!!" },
                ];

                foreach (BuildingDataByStreetParameter buildingDataByStreetParameter in buildingDataByStreetParameters)
                {
                    ObjectResult objectResult = Assert.IsType<ObjectResult>(await controller.GetByStreetAsync(buildingDataByStreetParameter));
                    Assert.Equal(400, objectResult.StatusCode);
                }

                // Past the guards no database answers: the search reports it, never an empty street.
                ObjectResult objectResult_NoDatabase = Assert.IsType<ObjectResult>(await controller.GetByStreetAsync(new BuildingDataByStreetParameter() { Text = "Korfantego" }));
                Assert.Equal(500, objectResult_NoDatabase.StatusCode);
            }
            finally
            {
                File.Delete(path);
            }
        }

        /// <summary>
        /// Verifies <see cref="BuildingDataByStreetResult"/> and <see cref="BuildingDataByStreetItem"/> survive the DiGi string round trip, and that their copy constructors copy every member, the lists into new lists.
        /// </summary>
        [Fact]
        public void BuildingDataByStreetResult_CopyAndSerialization()
        {
            BuildingDataByStreetItem buildingDataByStreetItem = new("38F62226-BF97-F520-E053-CA2BA8C0BE14", ["19", "19A"], new JsonObject() { ["reference"] = "38F62226-BF97-F520-E053-CA2BA8C0BE14", ["storeys"] = 4, ["floor_area"] = 249.74 });
            BuildingDataByStreetResult buildingDataByStreetResult = new("ul. Wojciecha Korfantego", "Warszawa", "0918123", "09357", [55417, 55418], 88, 87, 87, [buildingDataByStreetItem]);

            Core.xUnit.Query.SerializationCheck(buildingDataByStreetItem);
            Core.xUnit.Query.SerializationCheck(buildingDataByStreetResult);

            BuildingDataByStreetItem buildingDataByStreetItem_Copy = new(buildingDataByStreetItem);
            Assert.Equal(buildingDataByStreetItem.Reference, buildingDataByStreetItem_Copy.Reference);
            Assert.Equal(["19", "19A"], buildingDataByStreetItem_Copy.HouseNumbers);
            Assert.Equal(4, buildingDataByStreetItem_Copy.BuildingData?["storeys"]?.GetValue<int>());
            Assert.Equal(249.74, buildingDataByStreetItem_Copy.BuildingData?["floor_area"]?.GetValue<double>());

            BuildingDataByStreetResult buildingDataByStreetResult_Copy = new(buildingDataByStreetResult);
            Assert.Equal("ul. Wojciecha Korfantego", buildingDataByStreetResult_Copy.StreetName);
            Assert.Equal("Warszawa", buildingDataByStreetResult_Copy.LocalityName);
            Assert.Equal("0918123", buildingDataByStreetResult_Copy.SIMC);
            Assert.Equal("09357", buildingDataByStreetResult_Copy.ULIC);
            Assert.Equal([55417, 55418], buildingDataByStreetResult_Copy.CountyIds);
            Assert.Equal(88, buildingDataByStreetResult_Copy.AddressPoints);
            Assert.Equal(87, buildingDataByStreetResult_Copy.Buildings);
            Assert.Equal(87L, buildingDataByStreetResult_Copy.Count);
            BuildingDataByStreetItem buildingDataByStreetItem_Result = Assert.Single(buildingDataByStreetResult_Copy.Items!);
            Assert.Equal(["19", "19A"], buildingDataByStreetItem_Result.HouseNumbers);

            BuildingDataByStreetResult buildingDataByStreetResult_CountOnly = new(null, "Wioska", "0000001", null, [1], 3, 2, 1, null);
            Core.xUnit.Query.SerializationCheck(buildingDataByStreetResult_CountOnly);
            Assert.Null(new BuildingDataByStreetResult(buildingDataByStreetResult_CountOnly).Items);
        }

        /// <summary>
        /// End to end on the local test database (the <c>byaddress</c> fixture: street <c>Byaddressowa</c>, house 1 matched to a building with a <c>building_data</c> row, house 3 to a building without one, both under scratch county part 910401): one <c>bystreet</c> call answers the street's address points, buildings and filtered count, by text or by the TERYT pair, and optionally the building rows with their house numbers.
        /// <para>The scratch county part has no <c>administrative_areal_2d</c> row, so it widens to itself. Returns without asserting when the conf is absent or the database is unreachable.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task BuildingDataController_ByStreet_CountsAndRows()
        {
            ByAddressFixture? fixture = await ByAddressFixture.TryCreateAsync();
            if (fixture is null)
            {
                return;
            }

            await using (fixture)
            {
                BuildingDataController controller = fixture.Controller;

                // By text, count only: two points, two buildings, one building_data row.
                BuildingDataByStreetResult buildingDataByStreetResult = await ByStreetResultAsync(controller, new BuildingDataByStreetParameter() { Text = ByAddressFixture.StreetName });
                Assert.Equal(ByAddressFixture.StreetName, buildingDataByStreetResult.StreetName);
                Assert.Equal("Warszawa", buildingDataByStreetResult.LocalityName);
                Assert.Equal(ByAddressFixture.SIMC, buildingDataByStreetResult.SIMC);
                Assert.Equal(ByAddressFixture.ULIC, buildingDataByStreetResult.ULIC);
                Assert.Equal([ByAddressFixture.CountyId_Data], buildingDataByStreetResult.CountyIds);
                Assert.Equal(2, buildingDataByStreetResult.AddressPoints);
                Assert.Equal(2, buildingDataByStreetResult.Buildings);
                Assert.Equal(1L, buildingDataByStreetResult.Count);
                Assert.Null(buildingDataByStreetResult.Items);

                // The caller's filters narrow the count.
                buildingDataByStreetResult = await ByStreetResultAsync(controller, new BuildingDataByStreetParameter() { Text = ByAddressFixture.StreetName, FilterGroup = new FilterGroup() { FilterConditions = [new FilterCondition() { ColumnUniqueId = "storeys", FilterOperator = FilterOperator.GreaterThan, Value = 10 }] } });
                Assert.Equal(0L, buildingDataByStreetResult.Count);
                Assert.Equal(2, buildingDataByStreetResult.Buildings);

                // By the TERYT pair, with rows: the building that has data, its house number and the projected column.
                buildingDataByStreetResult = await ByStreetResultAsync(controller, new BuildingDataByStreetParameter() { SIMC = ByAddressFixture.SIMC, ULIC = ByAddressFixture.ULIC, CountyId = ByAddressFixture.CountyId_Data, ColumnUniqueIds = ["floor_area"], Limit = 5 });
                Assert.Equal(1L, buildingDataByStreetResult.Count);
                BuildingDataByStreetItem buildingDataByStreetItem = Assert.Single(buildingDataByStreetResult.Items!);
                Assert.Equal(ByAddressFixture.Reference_With_Data, buildingDataByStreetItem.Reference);
                Assert.Equal(["1"], buildingDataByStreetItem.HouseNumbers);
                Assert.Equal(ByAddressFixture.FloorArea, buildingDataByStreetItem.BuildingData?["floor_area"]?.GetValue<double>());
                Assert.Equal(ByAddressFixture.Reference_With_Data, buildingDataByStreetItem.BuildingData?["reference"]?.GetValue<string>());

                // A street the locality does not hold answers zeros, not an error.
                buildingDataByStreetResult = await ByStreetResultAsync(controller, new BuildingDataByStreetParameter() { SIMC = ByAddressFixture.SIMC, ULIC = "XUNIT-ULIC-NONE", CountyId = ByAddressFixture.CountyId_Data });
                Assert.Equal(0, buildingDataByStreetResult.AddressPoints);
                Assert.Equal(0, buildingDataByStreetResult.Buildings);
                Assert.Equal(0L, buildingDataByStreetResult.Count);

                // An unknown filter column, and an unknown projected column, are refused naming the column.
                ObjectResult objectResult_Filter = Assert.IsType<ObjectResult>(await controller.GetByStreetAsync(new BuildingDataByStreetParameter() { Text = ByAddressFixture.StreetName, FilterGroup = new FilterGroup() { FilterConditions = [new FilterCondition() { ColumnUniqueId = "no_such_column", FilterOperator = FilterOperator.Equals, Value = 1 }] } }));
                Assert.Equal(400, objectResult_Filter.StatusCode);

                ObjectResult objectResult_Column = Assert.IsType<ObjectResult>(await controller.GetByStreetAsync(new BuildingDataByStreetParameter() { Text = ByAddressFixture.StreetName, ColumnUniqueIds = ["no_such_column"], Limit = 1 }));
                Assert.Equal(400, objectResult_Column.StatusCode);

                // A text no address point matches answers 404.
                ObjectResult objectResult_NotFound = Assert.IsType<ObjectResult>(await controller.GetByStreetAsync(new BuildingDataByStreetParameter() { Text = "Qxzwvjk", CountyId = ByAddressFixture.CountyId_Data }));
                Assert.Equal(404, objectResult_NotFound.StatusCode);
            }

            static async Task<BuildingDataByStreetResult> ByStreetResultAsync(BuildingDataController buildingDataController, BuildingDataByStreetParameter buildingDataByStreetParameter)
            {
                ContentResult contentResult = Assert.IsType<ContentResult>(await buildingDataController.GetByStreetAsync(buildingDataByStreetParameter));
                JsonObject? jsonObject = JsonNode.Parse(contentResult.Content ?? string.Empty) as JsonObject;
                Assert.NotNull(jsonObject);
                return new BuildingDataByStreetResult(jsonObject);
            }
        }
    }
}
