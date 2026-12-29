using DiGi.Core.Classes;
using DiGi.GIS.PostgreSQL.UI.Classes;
using DiGi.PostgreSQL;
using DiGi.PostgreSQL.Classes;
using DiGi.User.Classes;
using DiGi.User.PostgreSQL;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what <see cref="UIPostgreSQLUserSetPasswordTask.SetPasswordAsync"/> does without the dialog: a password the rules of 21 §5 point 7 refuse - 11 and 129 characters, one containing the address, one on the common-password list - is refused and writes nothing at all, not even a token is ended; a valid password is stored, moves <c>sessions_valid_from</c> and ends the account's access tokens, and with the option off it keeps them; an account that does not exist is refused.
        /// <para>Runs against a throwaway database name that is dropped either side of the run. Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test (0.9 s): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UIPostgreSQLUserSetPasswordTask_SetPassword()
        {
            const string database = "user_xunit_setpassword";
            const string email = "xunit.setpassword@example.com";
            const string password_Old = "OldPassword12345";
            const string password_New = "NewPassword12345";
            const string password_TokensKept = "TokensKept1234567";

            UserPostgreSQLConverter? userPostgreSQLConverter_Configured = DiGi.User.PostgreSQL.Create.UserPostgreSQLConverterManager()?.GetPostgreSQLConverter<UserPostgreSQLConverter>();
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
                Assert.Single(await userPostgreSQLConverter.InsertAsync([new User.Classes.User(email) { Level = (int)DiGi.User.Enums.UserLevel.Owner }]));
                await SeedAccessTokenAsync(email);

                UIPostgreSQLUserSetPasswordTask uiPostgreSQLUserSetPasswordTask = new(userPostgreSQLConverter);

                // Every password the rules refuse, offered for an account that exists. Nothing may be written for
                // any of them - not the credential, not the moment, and not even the tokens the option would end.
                string[] refused = [new string('a', 11), new string('a', 129), email + "12", "password1234"];
                foreach (string password_Refused in refused)
                {
                    await Assert.ThrowsAsync<BackgroundTaskFailureException>(() => uiPostgreSQLUserSetPasswordTask.SetPasswordAsync(email, password_Refused, true, CancellationToken.None));
                }

                Assert.Null(await userPostgreSQLConverter.GetUserCredentialAsync(email));
                Assert.Null(await userPostgreSQLConverter.GetSessionsValidFromAsync(email));
                Assert.Single((await userPostgreSQLConverter.GetUserAccessTokensAsync(email))!);

                // A valid password: stored, the moment moves, the tokens end - and the old password no longer
                // verifies, which is what the manual check in the tray looks at.
                Assert.True(await uiPostgreSQLUserSetPasswordTask.SetPasswordAsync(email, password_New, true, CancellationToken.None));

                DiGi.User.Classes.UserCredential? userCredential = await userPostgreSQLConverter.GetUserCredentialAsync(email);
                Assert.NotNull(userCredential);
                Assert.True(userCredential!.IsPasswordValid(password_New));
                Assert.False(userCredential.IsPasswordValid(password_Old));
                Assert.NotNull(await userPostgreSQLConverter.GetSessionsValidFromAsync(email));
                Assert.Empty((await userPostgreSQLConverter.GetUserAccessTokensAsync(email))!);

                // The option unticked: the tokens are kept, the password and the moment still change.
                await SeedAccessTokenAsync(email);
                Assert.True(await uiPostgreSQLUserSetPasswordTask.SetPasswordAsync(email, password_TokensKept, false, CancellationToken.None));
                Assert.Single((await userPostgreSQLConverter.GetUserAccessTokensAsync(email))!);
                Assert.True((await userPostgreSQLConverter.GetUserCredentialAsync(email))!.IsPasswordValid(password_TokensKept));
                Assert.NotNull(await userPostgreSQLConverter.GetSessionsValidFromAsync(email));

                // An account that does not exist is refused, and it is not brought into being.
                await Assert.ThrowsAsync<BackgroundTaskFailureException>(() => uiPostgreSQLUserSetPasswordTask.SetPasswordAsync("xunit.setpassword.nobody@example.com", password_New, true, CancellationToken.None));
                Assert.Null(await userPostgreSQLConverter.GetUserCredentialAsync("xunit.setpassword.nobody@example.com"));
            }
            finally
            {
                await connectionData.RemoveDatabaseAsync(database, string.Empty);
            }

            async Task SeedAccessTokenAsync(string email_Token)
            {
                await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
                await npgsqlConnection.OpenAsync();
                Assert.True(await DiGi.User.PostgreSQL.Create.TableAsync_UserAccessToken(npgsqlConnection));

                await using NpgsqlCommand npgsqlCommand = new($"INSERT INTO {DiGi.User.PostgreSQL.Constants.TableName.UserAccessToken} (id, email, name, scope, token_hash, created_at, expires_at) VALUES (gen_random_uuid(), '{email_Token}', 'xunit', 'test', gen_random_uuid()::text, now(), now() + interval '1 day');", npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
            }
        }
    }
}
