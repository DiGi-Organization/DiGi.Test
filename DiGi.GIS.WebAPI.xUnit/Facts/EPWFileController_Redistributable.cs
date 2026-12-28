using DiGi.GIS.WebAPI.Classes;
using DiGi.PostgreSQL.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies on the throwaway main test database that no public route answers a weather file that may not be passed on: <c>gis/epwfile/item</c> answers the next station and its id, <c>gis/epwfile/locations</c> leaves the station out, and <c>gis/epwfile/itembyid</c> answers 403 with a message, without the file and without the id header.
        /// <para>The IMGW fixture is stored twice as scratch rows (<c>XUNIT-WEATHER-API-*</c>) far outside Poland, the nearer one with an IWEC source, and removed before and after. Medium test (a live database server). Reference: DiGi.GIS.WebAPI#116.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task EPWFileController_Redistributable()
        {
            const double x = 9999998;
            const double y = -9999997;

            (ConnectionData connectionData_Main, _) = SolarRadiationTestConnectionDatas();

            EPW.Classes.EPWFile? ePWFile_Fixture = EPW.Modify.Read(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "POL_MZ_Warszawa-Chopina.Intl.AP.123750_IMGW.epw"));
            Assert.NotNull(ePWFile_Fixture);
            string json_Fixture = ePWFile_Fixture.ToJsonObject()!.ToJsonString();

            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();
            Assert.True(await PostgreSQL.Create.TableAsync_EPWFile(npgsqlConnection));

            string commandText_Cleanup = $"DELETE FROM {PostgreSQL.Constants.TableName.EPWFile} WHERE name LIKE 'XUNIT-WEATHER-API-%';";
            await ExecuteSolarRadiationAsync(npgsqlConnection, commandText_Cleanup);
            try
            {
                int id_IWEC = await InsertAsync("XUNIT-WEATHER-API-IWEC", x, "IWEC Data");
                int id_IMGW = await InsertAsync("XUNIT-WEATHER-API-IMGW", x + 9000, "IMGW");

                PostgreSQL.Classes.EPWFilePostgreSQLConverter ePWFilePostgreSQLConverter = new(connectionData_Main);
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(SolarRadiationConfigurationFilePath(true));

                string? json_IMGW = (await ePWFilePostgreSQLConverter.GetEPWFileByIdAsync(id_IMGW))?.ToJsonObject()?.ToJsonString();
                Assert.NotNull(json_IMGW);

                EPWFileController controller_ByLocation = Controller();
                ContentResult contentResult_ByLocation = Assert.IsType<ContentResult>(await controller_ByLocation.GetEPWFileAsync(x, y));
                Assert.Equal(json_IMGW, contentResult_ByLocation.Content);
                Assert.Equal(id_IMGW.ToString(CultureInfo.InvariantCulture), controller_ByLocation.HttpContext.Response.Headers[Constants.Header.EPWFileId].ToString());

                EPWFileController controller_Refused = Controller();
                ObjectResult objectResult_Refused = Assert.IsType<ObjectResult>(await controller_Refused.GetEPWFileByIdAsync(id_IWEC));
                Assert.Equal(StatusCodes.Status403Forbidden, objectResult_Refused.StatusCode);
                Assert.Equal("The licence of this weather file does not allow passing it on", objectResult_Refused.Value);
                Assert.False(controller_Refused.HttpContext.Response.Headers.ContainsKey(Constants.Header.EPWFileId));

                Assert.Equal(json_IMGW, Assert.IsType<ContentResult>(await Controller().GetEPWFileByIdAsync(id_IMGW)).Content);

                ContentResult contentResult_Locations = Assert.IsType<ContentResult>(await Controller().GetEPWFileLocationsAsync());
                List<PostgreSQL.Classes.EPWFileLocationResult>? ePWFileLocationResults = Core.Convert.ToDiGi<PostgreSQL.Classes.EPWFileLocationResult>(contentResult_Locations.Content);
                Assert.NotNull(ePWFileLocationResults);
                Assert.DoesNotContain(ePWFileLocationResults, ePWFileLocationResult => ePWFileLocationResult.Id == id_IWEC);
                Assert.Single(ePWFileLocationResults, ePWFileLocationResult => ePWFileLocationResult.Id == id_IMGW);

                EPWFileController Controller()
                {
                    return new EPWFileController(gISWebAPIConfigurationFileWatcher, ePWFilePostgreSQLConverter)
                    {
                        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
                    };
                }
            }
            finally
            {
                await ExecuteSolarRadiationAsync(npgsqlConnection, commandText_Cleanup);
            }

            async Task<int> InsertAsync(string name, double x_Station, string source)
            {
                JsonObject jsonObject = JsonNode.Parse(json_Fixture)!.AsObject();
                jsonObject["Location"]!["Source"] = source;

                await using NpgsqlCommand npgsqlCommand = new($"INSERT INTO {PostgreSQL.Constants.TableName.EPWFile} (name, x, y, object) VALUES (@name, @x, @y, @object) RETURNING id;", npgsqlConnection);
                npgsqlCommand.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text) { Value = name });
                npgsqlCommand.Parameters.Add(new NpgsqlParameter("x", NpgsqlDbType.Double) { Value = x_Station });
                npgsqlCommand.Parameters.Add(new NpgsqlParameter("y", NpgsqlDbType.Double) { Value = y });
                npgsqlCommand.Parameters.Add(new NpgsqlParameter("object", NpgsqlDbType.Jsonb) { Value = jsonObject.ToJsonString() });
                return (int)(await npgsqlCommand.ExecuteScalarAsync() ?? throw new InvalidOperationException("No id was returned"));
            }
        }
    }
}
