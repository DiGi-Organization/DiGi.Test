using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Classes;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the assistant usage counts: a missing row counts as 0, the first add of a day starts from it and every later add adds to it, own models and the operator's models count in separate rows, two adds at the same moment are both counted, a negative number is refused and changes nothing, an unknown account adds nothing, rows older than 90 days are removed by the add and by the sweep of their own, a row of exactly 90 days is kept, and deleting the account removes its rows.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_AssistantUsage()
        {
            const string database = "user_xunit_assistantusage";
            const string email = "xunit.usage@example.com";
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
                List<string> userIds = await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email)]);
                Assert.Single(userIds);
                int id = int.Parse(userIds[0], CultureInfo.InvariantCulture);

                // A missing row counts as 0, also before the table exists: nothing has been used today.
                AssistantUsage usage_Empty = (await userPostgreSQLConverter.GetAssistantUsageAsync(email, true))!;
                Assert.NotNull(usage_Empty);
                Assert.Equal(0, usage_Empty.Messages);
                Assert.Equal(0, usage_Empty.Tokens);
                Assert.Equal(DateTime.UtcNow.Date, usage_Empty.Day.UtcDateTime.Date);

                // The first add of the day starts from 0; every later add adds to the totals of the day.
                AssistantUsage usage_First = (await userPostgreSQLConverter.AddAssistantUsageAsync(email, true, 3, 40))!;
                Assert.NotNull(usage_First);
                Assert.Equal(3, usage_First.Messages);
                Assert.Equal(40, usage_First.Tokens);
                Assert.True(usage_First.OwnModel);

                Assert.Equal(8, (await userPostgreSQLConverter.AddAssistantUsageAsync(email, true, 5, 10))!.Messages);
                Assert.Equal(50, (await userPostgreSQLConverter.GetAssistantUsageAsync(email, true))!.Tokens);

                // Own models and the operator's models count in separate rows.
                AssistantUsage usage_DiGi = (await userPostgreSQLConverter.AddAssistantUsageAsync(email, false, 2, 7))!;
                Assert.Equal(2, usage_DiGi.Messages);
                Assert.Equal(7, usage_DiGi.Tokens);
                Assert.False(usage_DiGi.OwnModel);
                Assert.Equal(8, (await userPostgreSQLConverter.GetAssistantUsageAsync(email, true))!.Messages);
                Assert.Equal(50, (await userPostgreSQLConverter.GetAssistantUsageAsync(email, true))!.Tokens);

                // A negative number is refused and changes nothing; an unknown account adds nothing.
                Assert.Null(await userPostgreSQLConverter.AddAssistantUsageAsync(email, true, -1, 0));
                Assert.Null(await userPostgreSQLConverter.AddAssistantUsageAsync(email, true, 0, -1));
                Assert.Null(await userPostgreSQLConverter.AddAssistantUsageAsync(email_Nobody, true, 1, 1));
                Assert.Equal(8, (await userPostgreSQLConverter.GetAssistantUsageAsync(email, true))!.Messages);
                Assert.Equal(50, (await userPostgreSQLConverter.GetAssistantUsageAsync(email, true))!.Tokens);

                // Two adds at the same moment are both counted: the day's row holds their sum afterwards.
                await Task.WhenAll(
                    userPostgreSQLConverter.AddAssistantUsageAsync(email, true, 1, 1),
                    userPostgreSQLConverter.AddAssistantUsageAsync(email, true, 2, 2));
                Assert.Equal(11, (await userPostgreSQLConverter.GetAssistantUsageAsync(email, true))!.Messages);
                Assert.Equal(53, (await userPostgreSQLConverter.GetAssistantUsageAsync(email, true))!.Tokens);

                // Rows older than 90 days are removed by the add; a row of exactly 90 days is kept.
                await ExecuteAsync($@"INSERT INTO {DiGi.User.PostgreSQL.Constants.TableName.AssistantUsage} (user_id, day, own_model, messages, tokens)
                    VALUES ({id}, (now() AT TIME ZONE 'utc')::date - 91, true, 1, 1),
                           ({id}, (now() AT TIME ZONE 'utc')::date - 90, true, 1, 1);");
                Assert.Equal(3, (await userPostgreSQLConverter.AddAssistantUsageAsync(email, false, 1, 1))!.Messages);
                Assert.Equal("1", await ScalarAsync($"SELECT count(*) FROM {DiGi.User.PostgreSQL.Constants.TableName.AssistantUsage} WHERE user_id = {id} AND day < (now() AT TIME ZONE 'utc')::date - 89;"));

                // The sweep of its own removes the old rows and keeps the day that is still within.
                await ExecuteAsync($@"INSERT INTO {DiGi.User.PostgreSQL.Constants.TableName.AssistantUsage} (user_id, day, own_model, messages, tokens)
                    VALUES ({id}, (now() AT TIME ZONE 'utc')::date - 91, false, 1, 1);");
                Assert.Equal(1, await userPostgreSQLConverter.DeleteOldAssistantUsageAsync());
                Assert.Equal("1", await ScalarAsync($"SELECT count(*) FROM {DiGi.User.PostgreSQL.Constants.TableName.AssistantUsage} WHERE user_id = {id} AND day < (now() AT TIME ZONE 'utc')::date - 89;"));

                // Deleting the account removes its rows.
                Assert.Equal(1, await userPostgreSQLConverter.DeleteUserByEmailAsync(email));
                Assert.Equal("0", await ScalarAsync($"SELECT count(*) FROM {DiGi.User.PostgreSQL.Constants.TableName.AssistantUsage} WHERE user_id = {id};"));
            }
            finally
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }

            async Task ExecuteAsync(string commandText)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
            }

            async Task<string?> ScalarAsync(string commandText)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                object? result = await npgsqlCommand.ExecuteScalarAsync();

                return result?.ToString();
            }
        }
    }
}
