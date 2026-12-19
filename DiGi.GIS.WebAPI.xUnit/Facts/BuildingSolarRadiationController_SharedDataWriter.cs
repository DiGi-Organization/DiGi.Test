using DiGi.GIS.WebAPI.Classes;
using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.PostgreSQL.Classes;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The throwaway user database of the shared data writer facts, on the same server as the main test database and dropped either side of the fact that owns it.
        /// </summary>
        private const string database_SolarRadiationUser = "user_xunit_giswebapi_sharedwriter";

        /// <summary>
        /// Verifies the account gate of both write routes without any database to read: a controller whose user extension is not loaded (no converter) and one whose converter has no connection data each refuse <c>setsolarradiation</c> and <c>setsolarradiations</c> with 400 while <c>AllowUpdateSolarRadiationData</c> is on.
        /// <para>Both refusals come back as 400 rather than 500, and the main and storage converters behind these controllers have no connection either - so had the gate not run first, the county lookup would have answered 500 instead. That is what makes this a fact about the gate and not about the body.</para>
        /// <para>Reference: DiGi.GIS.WebAPI#114.</para>
        /// </summary>
        [Fact]
        public async Task BuildingSolarRadiationController_Set_SharedDataWriter_DeniesWithoutAUserDatabase()
        {
            using GISWebAPIConfigurationFileWatcher watcher = new(SolarRadiationConfigurationFilePath(true));
            JsonObject? jsonObject = ScratchSolarRadiationResult(countyId_SolarRadiation, "XUNIT-SR-API", null).ToJsonObject();
            Assert.NotNull(jsonObject);
            JsonArray jsonArray = [jsonObject];

            // No user extension: nothing can establish that the account may write, so nothing may.
            BuildingSolarRadiationController controller_NoConverter = SolarRadiationController(watcher, null, null, "reviewer@example.com");
            Assert.IsType<BadRequestResult>(await controller_NoConverter.SetSolarRadiationAsync(jsonObject));
            Assert.IsType<BadRequestResult>(await controller_NoConverter.SetSolarRadiationsAsync(jsonArray));

            // A converter that cannot address a server: the read answers false, as it does for a database error.
            BuildingSolarRadiationController controller_NoConnection = SolarRadiationController(watcher, null, null, "reviewer@example.com", new UserPostgreSQLConverter(null));
            Assert.IsType<BadRequestResult>(await controller_NoConnection.SetSolarRadiationAsync(jsonObject));
            Assert.IsType<BadRequestResult>(await controller_NoConnection.SetSolarRadiationsAsync(jsonArray));
        }

        /// <summary>
        /// Verifies the account gate of both write routes against a user database of its own: an account that does not exist is refused, the switch being on accepts and stores with the token's email, switching it off refuses the very next write with nothing cached in between and leaves what was stored where it was, a missing column refuses, a database that is never created refuses, and the service-wide flag still refuses even for an account whose switch is on.
        /// <para>Medium test (three live database servers): it seeds a <c>building_2d</c> row under the scratch part 990311 and drops both scratch partitions and the user database before and after. The column is dropped only from that user database - re-migrating it in a shared one would switch every owner-level account on.</para>
        /// <para>Reference: DiGi.GIS.WebAPI#114.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task BuildingSolarRadiationController_Set_SharedDataWriter()
        {
            const string email = "xunit.sharedwriter@giswebapi.example.com";
            const string email_Nobody = "xunit.nobody@giswebapi.example.com";

            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = SolarRadiationTestConnectionDatas();

            using GISWebAPIConfigurationFileWatcher watcher = new(SolarRadiationConfigurationFilePath(true));
            ConnectionData connectionData_User = new(connectionData_Main, database_SolarRadiationUser);
            UserPostgreSQLConverter userPostgreSQLConverter = new(connectionData_User);

            try
            {
                await connectionData_User.RemoveDatabaseAsync(database_SolarRadiationUser, string.Empty);
            }
            catch (NpgsqlException)
            {
                return;
            }

            BuildingSolarRadiationController controller = SolarRadiationController(watcher, connectionData_Main, connectionData_Storage, email, userPostgreSQLConverter);
            JsonObject jsonObject = ScratchSolarRadiationResult(countyId_SolarRadiation, "XUNIT-SR-API", null).ToJsonObject()!;
            JsonArray jsonArray = [jsonObject];

            await CleanupSolarRadiationScratchAsync(connectionData_Main, connectionData_Storage);
            try
            {
                await using (NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Main))
                {
                    Assert.NotNull(npgsqlConnection);
                    await npgsqlConnection.OpenAsync();

                    Assert.True(await PostgreSQL.Create.TableAsync_Building2D(npgsqlConnection));
                    Assert.True(await PostgreSQL.Create.TableAsync_Building2D_Partition(npgsqlConnection, countyId_SolarRadiation));
                    await ExecuteSolarRadiationAsync(npgsqlConnection, $"INSERT INTO {PostgreSQL.Constants.TableName.Building2D} (county_id, reference) VALUES ({countyId_SolarRadiation}, 'XUNIT-SR-API');");
                }

                // An account the user database does not hold: no means no, for both routes, before the table exists.
                Assert.IsType<BadRequestResult>(await controller.SetSolarRadiationAsync(jsonObject));
                Assert.IsType<BadRequestResult>(await controller.SetSolarRadiationsAsync(jsonArray));

                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.Single(await userPostgreSQLConverter.InsertAsync([new DiGi.User.Classes.User(email) { Level = (int)DiGi.User.Enums.UserLevel.Owner }]));
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, true));

                // Switch on: both routes accept, and the stored row carries the token's email rather than the body's.
                Assert.IsType<OkObjectResult>(await controller.SetSolarRadiationAsync(ScratchSolarRadiationResult(countyId_SolarRadiation, "XUNIT-SR-API", "forged@example.com").ToJsonObject()));
                Assert.IsType<OkObjectResult>(await controller.SetSolarRadiationsAsync(jsonArray));

                ContentResult contentResult = Assert.IsType<ContentResult>(await controller.GetSolarRadiationByBuildingModelIdAsync(990311001L, countyId_SolarRadiation, 50, 1, null));
                GIS.Classes.BuildingSolarRadiationResult? buildingSolarRadiationResult_Stored = Core.Convert.ToDiGi<GIS.Classes.BuildingSolarRadiationResult>(contentResult.Content)?.FirstOrDefault();
                Assert.NotNull(buildingSolarRadiationResult_Stored);
                Assert.Equal(email, buildingSolarRadiationResult_Stored.UserEmail);

                // No cache: switched off, the very next write of either route is refused, and what was stored stays.
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, false));
                Assert.IsType<BadRequestResult>(await controller.SetSolarRadiationAsync(jsonObject));
                Assert.IsType<BadRequestResult>(await controller.SetSolarRadiationsAsync(jsonArray));

                ContentResult contentResult_After = Assert.IsType<ContentResult>(await controller.GetSolarRadiationByBuildingModelIdAsync(990311001L, countyId_SolarRadiation, 50, 1, null));
                Assert.Equal(contentResult.Content, contentResult_After.Content);

                // An account the user database does not hold is refused even though this one may write.
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, true));
                BuildingSolarRadiationController controller_Nobody = SolarRadiationController(watcher, connectionData_Main, connectionData_Storage, email_Nobody, userPostgreSQLConverter);
                Assert.IsType<BadRequestResult>(await controller_Nobody.SetSolarRadiationAsync(jsonObject));
                Assert.IsType<BadRequestResult>(await controller_Nobody.SetSolarRadiationsAsync(jsonArray));

                // A users table that predates the column: the read cannot establish the value, so it refuses.
                await ExecuteSolarRadiationUserAsync("ALTER TABLE users DROP COLUMN shared_data_writer;");
                Assert.IsType<BadRequestResult>(await controller.SetSolarRadiationAsync(jsonObject));
                Assert.IsType<BadRequestResult>(await controller.SetSolarRadiationsAsync(jsonArray));
                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, true));

                // A database that is never created: a read must not create one, and it refuses rather than answers.
                BuildingSolarRadiationController controller_NoDatabase = SolarRadiationController(watcher, connectionData_Main, connectionData_Storage, email, new UserPostgreSQLConverter(new ConnectionData(connectionData_Main, "user_xunit_giswebapi_nodb")));
                Assert.IsType<BadRequestResult>(await controller_NoDatabase.SetSolarRadiationAsync(jsonObject));
                Assert.IsType<BadRequestResult>(await controller_NoDatabase.SetSolarRadiationsAsync(jsonArray));

                // The service-wide flag still refuses first, even for an account whose switch is on.
                using GISWebAPIConfigurationFileWatcher watcher_FlagOff = new(SolarRadiationConfigurationFilePath(false));
                BuildingSolarRadiationController controller_FlagOff = SolarRadiationController(watcher_FlagOff, connectionData_Main, connectionData_Storage, email, userPostgreSQLConverter);
                Assert.IsType<BadRequestResult>(await controller_FlagOff.SetSolarRadiationAsync(jsonObject));
                Assert.IsType<BadRequestResult>(await controller_FlagOff.SetSolarRadiationsAsync(jsonArray));
            }
            finally
            {
                await CleanupSolarRadiationScratchAsync(connectionData_Main, connectionData_Storage);

                try
                {
                    await connectionData_User.RemoveDatabaseAsync(database_SolarRadiationUser, string.Empty);
                }
                catch (NpgsqlException)
                {
                }
            }

            async Task ExecuteSolarRadiationUserAsync(string commandText)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_User)!;
                await npgsqlConnection.OpenAsync();
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
            }
        }

        /// <summary>
        /// Builds a stored solar radiation controller whose account gate answers yes: <paramref name="email"/> is upserted into a throwaway user database on the test server with the switch on, so a write reaches the county lookup and the write itself.
        /// <para>Nothing else about the controller differs from <see cref="SolarRadiationController"/>. The database is created when it is missing and the account is written with the switch on, so a fact never depends on what an earlier run left there.</para>
        /// </summary>
        /// <param name="watcher">The configuration watcher.</param>
        /// <param name="connectionData_Main">The main test database.</param>
        /// <param name="connectionData_Storage">The storage test database.</param>
        /// <param name="email">The email of the signed-in user, which has to be able to write.</param>
        /// <returns>The controller.</returns>
        private static async Task<BuildingSolarRadiationController> SolarRadiationControllerAsync(GISWebAPIConfigurationFileWatcher watcher, ConnectionData connectionData_Main, ConnectionData? connectionData_Storage, string email)
        {
            ConnectionData connectionData_User = new(connectionData_Main, database_SolarRadiationUser);
            UserPostgreSQLConverter userPostgreSQLConverter = new(connectionData_User);

            Assert.True(await userPostgreSQLConverter.CreateTableAsync());
            Assert.Single(await userPostgreSQLConverter.InsertAsync([new DiGi.User.Classes.User(email) { Level = (int)DiGi.User.Enums.UserLevel.Owner }]));
            Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email, true));

            return SolarRadiationController(watcher, connectionData_Main, connectionData_Storage, email, userPostgreSQLConverter);
        }
    }
}
