using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <c>user/shareddatawriter</c> answers 401 to a caller with no session and to one presenting a personal access token, the way the other read routes do. Needs no database: no refusal reaches it.
        /// </summary>
        [Fact]
        public async Task UserController_SharedDataWriter_NoToken()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();
            HttpClient httpClient = userWebAPIHost.HttpClient;

            Assert.Equal(HttpStatusCode.Unauthorized, (await httpClient.GetAsync("user/shareddatawriter")).StatusCode);

            SetBearer(httpClient, Create.UserAccessTokenString());
            Assert.Equal(HttpStatusCode.Unauthorized, (await httpClient.GetAsync("user/shareddatawriter")).StatusCode);
        }

        /// <summary>
        /// Tests <c>user/shareddatawriter</c> against a real database: a freshly seeded account reads off, the stored value shows through on the very next call with no cache, a switch-off does too, an account that does not exist reads off, and the in-process read that the GIS write routes call answers the same as the route for the same account. It also shows that read's fail-closed rule - a missing column and a database that cannot be opened each answer false - on databases of its own, so the shared test database keeps its column and its owner accounts keep their values.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test (0.8 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_SharedDataWriter_RoundTrip()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            UserPostgreSQLConverter userPostgreSQLConverter = userWebAPITestUser.UserPostgreSQLConverter;

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();
            HttpClient httpClient = userWebAPIHost.HttpClient;

            string? tokenString = await LoginAsync(httpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(httpClient, tokenString!);

            // A freshly seeded account has the switch off, and the route says so.
            Assert.False(await SharedDataWriterAsync());
            Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(UserWebAPITestUser.Email));

            // On reads true through the route and through the read behind it.
            Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(UserWebAPITestUser.Email, true));
            Assert.True(await SharedDataWriterAsync());
            Assert.True(await userPostgreSQLConverter.GetSharedDataWriterAsync(UserWebAPITestUser.Email));

            // No cache: a switch-off shows in the very next answer.
            Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(UserWebAPITestUser.Email, false));
            Assert.False(await SharedDataWriterAsync());
            Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(UserWebAPITestUser.Email));

            // The in-process read answers the same as the route for the same account, both ways round.
            foreach (bool value in new bool[] { true, false })
            {
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(UserWebAPITestUser.Email, value));
                Assert.Equal(await userPostgreSQLConverter.GetSharedDataWriterAsync(UserWebAPITestUser.Email), await SharedDataWriterAsync());
            }

            // An account that does not exist reads off through the route as well.
            SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.userwebapi.nosuch@example.com", DateTimeOffset.UtcNow)!);
            Assert.False(await SharedDataWriterAsync());

            // The fail-closed rule of the read the route and the GIS write routes both call. Both cases run on
            // databases of their own: dropping the column from the shared test database would be migrated back with
            // every owner-level account switched on, which is not this fact's to change.
            ConnectionData? connectionData = userPostgreSQLConverter.ConnectionData;
            Assert.NotNull(connectionData);

            const string database_MissingColumn = "user_webapi_shareddatawriter_nocolumn";
            const string database_MissingDatabase = "user_webapi_shareddatawriter_nodb";
            ConnectionData connectionData_MissingColumn = new(connectionData!, database_MissingColumn);
            UserPostgreSQLConverter userPostgreSQLConverter_MissingColumn = new(connectionData_MissingColumn);

            try
            {
                await connectionData_MissingColumn.RemoveDatabaseAsync(database_MissingColumn, string.Empty);
            }
            catch (NpgsqlException)
            {
                return;
            }

            try
            {
                Assert.True(await userPostgreSQLConverter_MissingColumn.CreateTableAsync());
                await ExecuteAsync(connectionData_MissingColumn, "ALTER TABLE users DROP COLUMN shared_data_writer;");
                Assert.False(await userPostgreSQLConverter_MissingColumn.GetSharedDataWriterAsync(UserWebAPITestUser.Email));

                // A database that is never created: a read must not create one, and a database error reads off.
                UserPostgreSQLConverter userPostgreSQLConverter_MissingDatabase = new(new ConnectionData(connectionData!, database_MissingDatabase));
                Assert.False(await userPostgreSQLConverter_MissingDatabase.GetSharedDataWriterAsync(UserWebAPITestUser.Email));
            }
            finally
            {
                await connectionData_MissingColumn.RemoveDatabaseAsync(database_MissingColumn, string.Empty);
            }

            async Task<bool> SharedDataWriterAsync()
            {
                return JsonNode.Parse(await httpClient.GetStringAsync("user/shareddatawriter"))!["SharedDataWriter"]!.GetValue<bool>();
            }

            static async Task ExecuteAsync(ConnectionData connectionData_Execute, string commandText)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Execute)!;
                await npgsqlConnection.OpenAsync();
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
            }
        }
    }
}
