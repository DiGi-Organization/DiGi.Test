using DiGi.EPW.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies, on the throwaway main test database, that the reads for public routes step over a station whose file may not be passed on: the nearest-station read answers the next one, and the station list leaves it out, while the reads for calculations on the server still see it.
        /// <para>The fact stores the IMGW fixture three times as scratch rows (<c>XUNIT-WEATHER-PG-*</c>) far outside Poland - with an IWEC source and with no source nearest to the point, and unchanged farther away - and removes them before and after. Medium test (a live database server). Reference: DiGi.GIS.WebAPI#116.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task EPWFilePostgreSQLConverter_Redistributable()
        {
            const double x = 9999999;
            const double y = 9999999;

            (ConnectionData connectionData_Main, _) = TestConnectionDatas();

            EPWFile? ePWFile_Fixture = EPW.Modify.Read(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "POL_MZ_Warszawa-Chopina.Intl.AP.123750_IMGW.epw"));
            Assert.NotNull(ePWFile_Fixture);
            string json_Fixture = ePWFile_Fixture.ToJsonObject()!.ToJsonString();

            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();
            Assert.True(await npgsqlConnection.TableAsync_EPWFile());

            string commandText_Cleanup = $"DELETE FROM {Constants.TableName.EPWFile} WHERE name LIKE 'XUNIT-WEATHER-PG-%';";
            await ExecuteAsync(npgsqlConnection, commandText_Cleanup);
            try
            {
                int id_IWEC = await InsertAsync("XUNIT-WEATHER-PG-IWEC", x, "IWEC Data");
                int id_Unknown = await InsertAsync("XUNIT-WEATHER-PG-UNKNOWN", x + 1000, null);
                int id_IMGW = await InsertAsync("XUNIT-WEATHER-PG-IMGW", x + 9000, "IMGW");

                EPWFilePostgreSQLConverter ePWFilePostgreSQLConverter = new(connectionData_Main);

                Assert.Equal(id_IWEC, (await ePWFilePostgreSQLConverter.GetEPWFileWithIdAsync(x, y))?.Id);

                (int Id, EPWFile EPWFile)? ePWFileWithId = await ePWFilePostgreSQLConverter.GetRedistributableEPWFileWithIdAsync(x, y);
                Assert.NotNull(ePWFileWithId);
                Assert.Equal(id_IMGW, ePWFileWithId.Value.Id);
                Assert.Equal((await ePWFilePostgreSQLConverter.GetEPWFileByIdAsync(id_IMGW))?.ToJsonObject()?.ToJsonString(), ePWFileWithId.Value.EPWFile.ToJsonObject()!.ToJsonString());

                List<(int Id, double X, double Y)>? ePWFileLocations = await ePWFilePostgreSQLConverter.GetEPWFileLocationsAsync();
                Assert.NotNull(ePWFileLocations);
                Assert.Contains(ePWFileLocations, ePWFileLocation => ePWFileLocation.Id == id_IWEC);
                Assert.Contains(ePWFileLocations, ePWFileLocation => ePWFileLocation.Id == id_Unknown);

                List<(int Id, double X, double Y)>? ePWFileLocations_Redistributable = await ePWFilePostgreSQLConverter.GetRedistributableEPWFileLocationsAsync();
                Assert.NotNull(ePWFileLocations_Redistributable);
                Assert.DoesNotContain(ePWFileLocations_Redistributable, ePWFileLocation => ePWFileLocation.Id == id_IWEC || ePWFileLocation.Id == id_Unknown);
                Assert.Equal((id_IMGW, x + 9000, y), Assert.Single(ePWFileLocations_Redistributable, ePWFileLocation => ePWFileLocation.Id == id_IMGW));
                Assert.Equal(ePWFileWithId.Value.Id, ePWFileLocations_Redistributable.NearestEPWFileId(x, y));

                int[] ids = [.. ePWFileLocations_Redistributable.Select(ePWFileLocation => ePWFileLocation.Id)];
                int[] ids_Ordered = [.. ids.Order()];
                Assert.Equal(ids_Ordered, ids);

                Assert.Null(await EPWFilePostgreSQLConverter.GetRedistributableEPWFileWithIdAsync(null, x, y));
                Assert.Null(await EPWFilePostgreSQLConverter.GetRedistributableEPWFileLocationsAsync(null));
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, commandText_Cleanup);
            }

            async Task<int> InsertAsync(string name, double x_Station, string? source)
            {
                JsonObject jsonObject = JsonNode.Parse(json_Fixture)!.AsObject();
                jsonObject["Location"]!["Source"] = source;

                await using NpgsqlCommand npgsqlCommand = new($"INSERT INTO {Constants.TableName.EPWFile} (name, x, y, object) VALUES (@name, @x, @y, @object) RETURNING id;", npgsqlConnection);
                npgsqlCommand.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text) { Value = name });
                npgsqlCommand.Parameters.Add(new NpgsqlParameter("x", NpgsqlDbType.Double) { Value = x_Station });
                npgsqlCommand.Parameters.Add(new NpgsqlParameter("y", NpgsqlDbType.Double) { Value = y });
                npgsqlCommand.Parameters.Add(new NpgsqlParameter("object", NpgsqlDbType.Jsonb) { Value = jsonObject.ToJsonString() });
                return (int)(await npgsqlCommand.ExecuteScalarAsync() ?? throw new InvalidOperationException("No id was returned"));
            }
        }
    }
}
