using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Enums;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the listing of every account's shared data writer: one row per account ordered by email however the rows were inserted, the stored value rather than a default derived from the level, a switch-on showing through in the very next listing with no cache, an account with no row absent from it rather than listed as off, both forms of the read answering the same listing, no connection data answering null rather than an empty list, and a database error reaching the caller instead of being reported as every account being off - the missing column and the database that does not exist each throw while the single-account read still answers false.
        /// <para>Runs against a throwaway database name that is dropped either side of the run; the column is dropped from that database only, never the shared test database, whose owner accounts would be switched on again by the migration.</para>
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test (0.6 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_SharedDataWriters()
        {
            const string database = "user_xunit_shareddatawriters";
            const string database_Missing = "user_xunit_shareddatawriters_missing";
            const string email_A = "xunit.writers.a@example.com";
            const string email_Z = "xunit.writers.z@example.com";
            const string email_Nobody = "xunit.nobody@example.com";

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

                // Inserted back to front, so only ORDER BY email can put them in the order asserted below. Both
                // start at the column default: the migration reaches rows that already exist, and these do not.
                Assert.Equal(2, (await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email_Z) { Level = (int)UserLevel.User }, new User.Classes.User(email_A) { Level = (int)UserLevel.Owner }])).Count);

                List<KeyValuePair<string, bool>>? sharedDataWriters = await userPostgreSQLConverter.GetSharedDataWritersAsync();
                Assert.NotNull(sharedDataWriters);
                Assert.Equal(2, sharedDataWriters.Count);
                Assert.Equal(email_A, sharedDataWriters[0].Key);
                Assert.False(sharedDataWriters[0].Value);
                Assert.Equal(email_Z, sharedDataWriters[1].Key);
                Assert.False(sharedDataWriters[1].Value);

                // The connection-taking form answers the same listing for the same database.
                List<KeyValuePair<string, bool>>? sharedDataWriters_Connected = await SharedDataWritersAsync();
                Assert.NotNull(sharedDataWriters_Connected);
                Assert.Equal(sharedDataWriters, sharedDataWriters_Connected);

                // No cache: a switch-on shows in the very next listing, for that account only.
                Assert.True(await userPostgreSQLConverter.SetSharedDataWriterAsync(email_A, true));
                List<KeyValuePair<string, bool>>? sharedDataWriters_Updated = await userPostgreSQLConverter.GetSharedDataWritersAsync();
                Assert.NotNull(sharedDataWriters_Updated);
                Assert.Equal(2, sharedDataWriters_Updated.Count);
                Assert.Contains(new KeyValuePair<string, bool>(email_A, true), sharedDataWriters_Updated);
                Assert.Contains(new KeyValuePair<string, bool>(email_Z, false), sharedDataWriters_Updated);

                // An account with no row is absent from the listing, not listed as off.
                Assert.DoesNotContain(sharedDataWriters_Updated, pair => pair.Key == email_Nobody);

                // No connection data answers null in both forms, never an empty listing that reads as "nobody
                // may write".
                Assert.Null(await new UserPostgreSQLConverter(null).GetSharedDataWritersAsync());
                Assert.Null(await UserPostgreSQLConverter.GetSharedDataWritersAsync(null));

                // A database that is never created: a read must not create one, and the error reaches the caller
                // instead of being answered as a value.
                ConnectionData connectionData_Missing = new(userPostgreSQLConverter_Configured.ConnectionData, database_Missing);
                await Assert.ThrowsAnyAsync<NpgsqlException>(() => new UserPostgreSQLConverter(connectionData_Missing).GetSharedDataWritersAsync());

                // The two reads differ on purpose. With the column gone the single-account read still answers
                // false, because a route must answer a value; the listing throws, because reporting every account
                // as off would be a claim about values that were never read.
                await ExecuteAsync("ALTER TABLE users DROP COLUMN shared_data_writer;");
                Assert.False(await userPostgreSQLConverter.GetSharedDataWriterAsync(email_A));
                await Assert.ThrowsAnyAsync<NpgsqlException>(() => userPostgreSQLConverter.GetSharedDataWritersAsync());
                await Assert.ThrowsAnyAsync<NpgsqlException>(() => SharedDataWritersAsync());
            }
            finally
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }

            async Task<List<KeyValuePair<string, bool>>?> SharedDataWritersAsync()
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                return await UserPostgreSQLConverter.GetSharedDataWritersAsync(npgsqlConnection);
            }

            async Task ExecuteAsync(string commandText)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
            }
        }
    }
}
