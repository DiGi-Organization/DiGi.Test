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
        /// Tests that <see cref="User.Query.AssistantAccess(int?)"/> denies by default: a missing, undefined and unknown value each read as Off.
        /// </summary>
        [Fact]
        public void Query_AssistantAccess()
        {
            Assert.Equal(AssistantAccess.Off, User.Query.AssistantAccess(null));
            Assert.Equal(AssistantAccess.Off, User.Query.AssistantAccess(0));
            Assert.Equal(AssistantAccess.Off, User.Query.AssistantAccess(1));
            Assert.Equal(AssistantAccess.OwnModels, User.Query.AssistantAccess(2));
            Assert.Equal(AssistantAccess.AllModels, User.Query.AssistantAccess(3));
            Assert.Equal(AssistantAccess.Off, User.Query.AssistantAccess(4));
            Assert.Equal(AssistantAccess.Off, User.Query.AssistantAccess(-1));
        }

        /// <summary>
        /// Tests the assistant access of an account over the life of a database that predates it: before the migration every account reads as Off; the migration gives the existing owner every model and everybody else Off; an owner switched off stays off when the migration runs again; a new account and an unknown one are Off, also a new owner until it is set; a stored value nobody knows reads as Off; the list answers the stored values, so an account nobody has chosen a value for yet is Undefined in it; Undefined and unknown values cannot be stored; and a change leaves the level and the names alone.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_AssistantAccess()
        {
            const string database = "user_xunit_assistantaccess";
            const string email = "xunit.assistant@example.com";
            const string email_Owner = "xunit.assistant.owner@example.com";
            const string email_New = "xunit.assistant.new@example.com";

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
                Assert.Equal(2, (await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email) { FirstName = "Ann", Level = (int)UserLevel.User }, new User.Classes.User(email_Owner) { Level = (int)UserLevel.Owner }])).Count);

                // A database from before the setting.
                await ExecuteAsync("ALTER TABLE users DROP COLUMN assistant_access;");
                Assert.Equal(AssistantAccess.Off, await userPostgreSQLConverter.GetAssistantAccessAsync(email));
                Assert.Equal(AssistantAccess.Off, await userPostgreSQLConverter.GetAssistantAccessAsync(email_Owner));

                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.Equal(AssistantAccess.Off, await userPostgreSQLConverter.GetAssistantAccessAsync(email));
                Assert.Equal(AssistantAccess.AllModels, await userPostgreSQLConverter.GetAssistantAccessAsync(email_Owner));

                // The owner's start value is given once: switched off means off.
                Assert.True(await userPostgreSQLConverter.SetAssistantAccessAsync(email_Owner, AssistantAccess.Off));
                Assert.True(await userPostgreSQLConverter.CreateTableAsync());
                Assert.Equal(AssistantAccess.Off, await userPostgreSQLConverter.GetAssistantAccessAsync(email_Owner));

                Assert.Single(await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email_New) { Level = (int)UserLevel.Owner }]));
                Assert.Equal(AssistantAccess.Off, await userPostgreSQLConverter.GetAssistantAccessAsync(email_New));
                Assert.Equal(AssistantAccess.Off, await userPostgreSQLConverter.GetAssistantAccessAsync("xunit.nobody@example.com"));

                Assert.True(await userPostgreSQLConverter.SetAssistantAccessAsync(email, AssistantAccess.OwnModels));
                Assert.Equal(AssistantAccess.OwnModels, await userPostgreSQLConverter.GetAssistantAccessAsync(email));
                User.Classes.User? user = await userPostgreSQLConverter.GetUserByEmailAsync(email);
                Assert.Equal("Ann", user?.FirstName);
                Assert.Equal((int)UserLevel.User, user?.Level);

                // Writing the user again, as every other path does, leaves the setting alone.
                Assert.Single(await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email) { FirstName = "Anna" }]));
                Assert.Equal(AssistantAccess.OwnModels, await userPostgreSQLConverter.GetAssistantAccessAsync(email));

                Assert.False(await userPostgreSQLConverter.SetAssistantAccessAsync(email, AssistantAccess.Undefined));
                Assert.False(await userPostgreSQLConverter.SetAssistantAccessAsync(email, (AssistantAccess)9));
                Assert.False(await userPostgreSQLConverter.SetAssistantAccessAsync("xunit.nobody@example.com", AssistantAccess.AllModels));
                Assert.Equal(AssistantAccess.OwnModels, await userPostgreSQLConverter.GetAssistantAccessAsync(email));

                List<KeyValuePair<string, AssistantAccess>>? assistantAccesses = await userPostgreSQLConverter.GetAssistantAccessesAsync();
                Assert.NotNull(assistantAccesses);
                Assert.Equal(3, assistantAccesses.Count);
                Assert.Contains(new KeyValuePair<string, AssistantAccess>(email, AssistantAccess.OwnModels), assistantAccesses);
                Assert.Contains(new KeyValuePair<string, AssistantAccess>(email_Owner, AssistantAccess.Off), assistantAccesses);

                // The list answers the stored values: an account nobody has chosen a value for yet is
                // Undefined in it, so the tray can name the accounts still without a value.
                Assert.Contains(new KeyValuePair<string, AssistantAccess>(email_New, AssistantAccess.Undefined), assistantAccesses);

                await ExecuteAsync("UPDATE users SET assistant_access = 9;");
                Assert.Equal(AssistantAccess.Off, await userPostgreSQLConverter.GetAssistantAccessAsync(email));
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
        }
    }
}
