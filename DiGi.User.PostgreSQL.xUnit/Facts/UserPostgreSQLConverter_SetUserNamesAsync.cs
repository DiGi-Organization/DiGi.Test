using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Enums;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="UserPostgreSQLConverter.SetUserNamesAsync(string?, string?, string?, int, System.Threading.CancellationToken)"/>: the names change, the level and the password credential do not, the stored <c>object</c> document carries the new names, clearing a name keeps the document (the <c>jsonb_set</c> NULL trap), and an unknown email changes nothing.
        /// <para>Runs against a throwaway database name that is dropped either side of the run, so nothing it does can reach the real one. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_SetUserNamesAsync()
        {
            const string database = "user_xunit_setusernames";
            const string email = "xunit.setusernames@example.com";
            const string password = "xunit-set-user-names-password";

            UserPostgreSQLConverter? userPostgreSQLConverter_Configured = Create.UserPostgreSQLConverterManager()?.GetPostgreSQLConverter<UserPostgreSQLConverter>();
            if (userPostgreSQLConverter_Configured?.ConnectionData is null)
            {
                return;
            }

            ConnectionData connectionData = new(userPostgreSQLConverter_Configured.ConnectionData, database);
            UserPostgreSQLConverter userPostgreSQLConverter = new(connectionData);

            try
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }
            catch (NpgsqlException)
            {
                return;
            }

            try
            {
                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.Single(await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email) { FirstName = "Old", LastName = "Name", Level = (int)UserLevel.Admin }]));
                Assert.True(await userPostgreSQLConverter.SetUserCredentialAsync(Create.UserCredential(email, password)));

                Assert.True(await userPostgreSQLConverter.SetUserNamesAsync(email, "Ada", "Lovelace"));

                User.Classes.User? user = await userPostgreSQLConverter.GetUserByEmailAsync(email);
                Assert.NotNull(user);
                Assert.Equal("Ada", user.FirstName);
                Assert.Equal("Lovelace", user.LastName);
                Assert.Equal((int)UserLevel.Admin, user.Level);
                Assert.True((await userPostgreSQLConverter.GetUserCredentialAsync(email)).IsPasswordValid(password));
                Assert.Equal(("Ada", "Lovelace"), await ObjectNamesAsync(connectionData, email));

                Assert.True(await userPostgreSQLConverter.SetUserNamesAsync(email, null, "Lovelace"));
                user = await userPostgreSQLConverter.GetUserByEmailAsync(email);
                Assert.NotNull(user);
                Assert.Null(user.FirstName);
                Assert.Equal("Lovelace", user.LastName);
                Assert.Equal((null, "Lovelace"), await ObjectNamesAsync(connectionData, email));

                Assert.False(await userPostgreSQLConverter.SetUserNamesAsync("xunit.nobody@example.com", "Ada", "Lovelace"));
                Assert.False(await userPostgreSQLConverter.SetUserNamesAsync(null, "Ada", "Lovelace"));
            }
            finally
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }
        }

        /// <summary>
        /// Reads the FirstName and LastName properties of a user's stored <c>object</c> document; fails the fact when the document itself is NULL.
        /// </summary>
        private static async Task<(string? FirstName, string? LastName)> ObjectNamesAsync(ConnectionData connectionData, string email)
        {
            await using NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData);
            Assert.NotNull(npgsqlConnection);
            await npgsqlConnection.OpenAsync();

            await using NpgsqlCommand npgsqlCommand = new($"SELECT object IS NULL, object->>'FirstName', object->>'LastName' FROM {UserPostgreSQLConverter.TableName} WHERE email = @email;", npgsqlConnection);
            npgsqlCommand.Parameters.AddWithValue("email", email);

            await using NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync();
            Assert.True(await npgsqlDataReader.ReadAsync());
            Assert.False(npgsqlDataReader.GetBoolean(0), "The object document was erased.");

            return (npgsqlDataReader.IsDBNull(1) ? null : npgsqlDataReader.GetString(1), npgsqlDataReader.IsDBNull(2) ? null : npgsqlDataReader.GetString(2));
        }
    }
}
