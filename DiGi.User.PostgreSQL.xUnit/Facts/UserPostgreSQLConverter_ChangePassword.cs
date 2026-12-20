using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Enums;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.User.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the password rule of 21 §5 point 7 in the one place both callers will use: the length bounds (12 and 128 accepted, 11 and 129 refused), no composition rule, an address contained in the password refused whatever its case, an entry of the local list refused while a password beside it is accepted, and blank or missing input refused. Existing passwords are not re-checked - the rule applies to a password being set.
        /// </summary>
        [Fact]
        public void Query_IsPasswordAcceptable()
        {
            const string email = "xunit.changepassword@example.com";

            // The length bounds, with no composition rule: twelve of the same character is a password.
            Assert.True(Query.IsPasswordAcceptable(new string('a', 12), email));
            Assert.True(Query.IsPasswordAcceptable(new string('a', 128), email));
            Assert.False(Query.IsPasswordAcceptable(new string('a', 11), email));
            Assert.False(Query.IsPasswordAcceptable(new string('a', 129), email));

            // The address is refused in any case, and only as a whole: a password that shares a fragment of it is not.
            Assert.False(Query.IsPasswordAcceptable("xunit.changepassword@example.com12", email));
            Assert.False(Query.IsPasswordAcceptable("XUNIT.CHANGEPASSWORD@EXAMPLE.COM12", email));
            Assert.True(Query.IsPasswordAcceptable("changepassword1234567", email));

            // The local list: an entry on it is refused, a password beside it is not.
            Assert.False(Query.IsPasswordAcceptable("password1234", email));
            Assert.True(Query.IsPasswordAcceptable("password1235", email));

            // Blank input is refused; an address to check against is not always there, and its absence only drops
            // that part of the rule rather than the whole one.
            Assert.False(Query.IsPasswordAcceptable(null, email));
            Assert.False(Query.IsPasswordAcceptable("            ", email));
            Assert.True(Query.IsPasswordAcceptable("correcthorsebattery", null));
        }

        /// <summary>
        /// Verifies what setting a password does in one call: it stores the new password, moves <c>sessions_valid_from</c> to that moment and ends the account's personal access tokens, leaving another account's tokens alone; asked to keep them it does. The new moment is read back by a new converter instance, as after a restart. A part that fails rolls the whole thing back - the password, the moment and the tokens are left as they were. An account that does not exist changes nothing.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test (0.8 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserPostgreSQLConverter_ChangePassword()
        {
            const string database = "user_xunit_changepassword";
            const string email = "xunit.changepassword@example.com";
            const string email_Other = "xunit.changepassword.other@example.com";
            const string password_Old = "OldPassword12345";
            const string password_New = "NewPassword12345";
            const string password_TokensKept = "TokensKept1234567";
            const string password_RolledBack = "RolledBack123456";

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
                Assert.Equal(2, (await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email) { Level = (int)UserLevel.Owner }, new User.Classes.User(email_Other) { Level = (int)UserLevel.Owner }])).Count);

                // An old password to be replaced, and one active token each for this account and for another one.
                Assert.True(await userPostgreSQLConverter.SetUserCredentialAsync(Create.UserCredential(email, password_Old)));
                await SeedAccessTokenAsync(email);
                await SeedAccessTokenAsync(email_Other);

                Assert.Null(await userPostgreSQLConverter.GetSessionsValidFromAsync(email));

                // One call, three things: the password is stored, the moment moves, this account's tokens end and
                // nobody else's are touched.
                Assert.True(await userPostgreSQLConverter.ChangePasswordAsync(Create.UserCredential(email, password_New), true));

                DiGi.User.Classes.UserCredential? userCredential = await userPostgreSQLConverter.GetUserCredentialAsync(email);
                Assert.NotNull(userCredential);
                Assert.True(userCredential!.IsPasswordValid(password_New));
                Assert.False(userCredential.IsPasswordValid(password_Old));

                DateTimeOffset? sessionsValidFrom = await userPostgreSQLConverter.GetSessionsValidFromAsync(email);
                Assert.NotNull(sessionsValidFrom);
                Assert.True(sessionsValidFrom > DateTimeOffset.UtcNow.AddMinutes(-5), "sessions_valid_from did not move to the change");

                Assert.Empty((await userPostgreSQLConverter.GetUserAccessTokensAsync(email))!);
                Assert.Single((await userPostgreSQLConverter.GetUserAccessTokensAsync(email_Other))!);

                // Read back by a new converter instance, as a restart would read it: the same moment from the row,
                // never from memory.
                UserPostgreSQLConverter userPostgreSQLConverter_Restarted = new(connectionData);
                Assert.Equal(sessionsValidFrom, await userPostgreSQLConverter_Restarted.GetSessionsValidFromAsync(email));

                // Asked to keep the tokens, they are kept - and the moment still moves.
                Assert.True(await userPostgreSQLConverter.ChangePasswordAsync(Create.UserCredential(email_Other, password_TokensKept), false));
                Assert.Single((await userPostgreSQLConverter.GetUserAccessTokensAsync(email_Other))!);
                Assert.NotNull(await userPostgreSQLConverter.GetSessionsValidFromAsync(email_Other));

                // An account that does not exist changes nothing and answers false, as the write it is built on does.
                Assert.False(await userPostgreSQLConverter.ChangePasswordAsync(Create.UserCredential("xunit.nobody@example.com", password_New), true));

                // A failing part rolls the whole thing back: with the tokens table gone the second statement cannot
                // run, so the password and the moment have to stay exactly as they were.
                await ExecuteAsync($"DROP TABLE {Constants.TableName.UserAccessToken};");
                await Assert.ThrowsAnyAsync<NpgsqlException>(() => userPostgreSQLConverter.ChangePasswordAsync(Create.UserCredential(email, password_RolledBack), true));

                DiGi.User.Classes.UserCredential? userCredential_After = await userPostgreSQLConverter.GetUserCredentialAsync(email);
                Assert.NotNull(userCredential_After);
                Assert.True(userCredential_After!.IsPasswordValid(password_New), "the password of the rolled back change was kept");
                Assert.False(userCredential_After.IsPasswordValid(password_RolledBack));
                Assert.Equal(sessionsValidFrom, await userPostgreSQLConverter.GetSessionsValidFromAsync(email));
            }
            finally
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }

            async Task SeedAccessTokenAsync(string email_Token)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                Assert.True(await Create.TableAsync_UserAccessToken(npgsqlConnection));

                await using NpgsqlCommand npgsqlCommand = new($"INSERT INTO {Constants.TableName.UserAccessToken} (id, email, name, scope, token_hash, created_at, expires_at) VALUES (gen_random_uuid(), '{email_Token}', 'xunit', 'test', 'xunit-hash-{email_Token}', now(), now() + interval '1 day');", npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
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
