using DiGi.PostgreSQL.Classes;
using DiGi.User.Classes;
using DiGi.User.PostgreSQL;
using DiGi.User.PostgreSQL.Classes;
using DiGi.User.WebAPI.Classes;
using DiGi.WebAPI.Classes;
using DiGi.WebAPI.Enums;
using Npgsql;
using System;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a wrong or missing current password at <c>user/password/change</c> answers the 401 of <c>user/login</c>, stores nothing, moves no <c>sessions_valid_from</c> and leaves the session alive, and that these failures count against the sign-in limit until it answers 429.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_ChangePassword_WrongCurrentPassword()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

            string? tokenString = await LoginAsync(userWebAPIHost.HttpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(userWebAPIHost.HttpClient, tokenString!);

            Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusCodeAsync(userWebAPIHost.HttpClient, UserWebAPITestUser.Email, "xunit-not-the-password"));
            Assert.Equal(HttpStatusCode.Unauthorized, await ChangePasswordStatusCodeAsync(userWebAPIHost.HttpClient, "xunit-not-the-password", "xunit-another-password"));
            Assert.Equal(HttpStatusCode.Unauthorized, await ChangePasswordStatusCodeAsync(userWebAPIHost.HttpClient, null, "xunit-another-password"));

            Assert.Null(await userWebAPITestUser.UserPostgreSQLConverter.GetSessionsValidFromAsync(UserWebAPITestUser.Email));
            Assert.True(await IsPasswordStoredAsync(userWebAPITestUser, UserWebAPITestUser.Email, UserWebAPITestUser.Password));
            Assert.Equal(HttpStatusCode.OK, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, tokenString!));

            // Three failures so far, one of them at login: the counter is shared, so the tenth is the seventh more here.
            for (int i = 0; i < Constants.SignIn.FailuresPerAccountAndAddress - 4; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, await ChangePasswordStatusCodeAsync(userWebAPIHost.HttpClient, "xunit-not-the-password", "xunit-another-password"));
            }

            using HttpResponseMessage httpResponseMessage = await PostPasswordAsync(userWebAPIHost.HttpClient, "xunit-not-the-password", "xunit-another-password", null);
            Assert.Equal(HttpStatusCode.TooManyRequests, httpResponseMessage.StatusCode);
            Assert.NotNull(httpResponseMessage.Headers.RetryAfter);
        }

        /// <summary>
        /// Tests the rules of a new password at <c>user/password/change</c>: 11 and 129 characters, one containing the address in another case, one from the common-password list and a missing one answer 400 and store nothing; 12 and 128 characters without upper case, digit or symbol are accepted.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_ChangePassword_NewPasswordRules()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

            string? tokenString = await LoginAsync(userWebAPIHost.HttpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(userWebAPIHost.HttpClient, tokenString!);

            string?[] passwords_Refused =
            [
                new string('q', 11),
                new string('q', 129),
                "my-" + UserWebAPITestUser.Email.ToUpperInvariant(),
                "password1234",
                null
            ];

            foreach (string? password in passwords_Refused)
            {
                Assert.Equal(HttpStatusCode.BadRequest, await ChangePasswordStatusCodeAsync(userWebAPIHost.HttpClient, UserWebAPITestUser.Password, password));
            }

            Assert.Null(await userWebAPITestUser.UserPostgreSQLConverter.GetSessionsValidFromAsync(UserWebAPITestUser.Email));
            Assert.True(await IsPasswordStoredAsync(userWebAPITestUser, UserWebAPITestUser.Email, UserWebAPITestUser.Password));

            string password_Current = UserWebAPITestUser.Password;
            foreach (string password in (string[])["qzvkxjwmfhtr", new('q', 128)])
            {
                SetBearer(userWebAPIHost.HttpClient, await ChangePasswordAsync(userWebAPIHost.HttpClient, password_Current, password, null));
                Assert.True(await IsPasswordStoredAsync(userWebAPITestUser, UserWebAPITestUser.Email, password));
                password_Current = password;
            }
        }

        /// <summary>
        /// Tests a successful change: <c>sessions_valid_from</c> moves; the presented token and another one signed in earlier are refused on the User routes and cannot be refreshed, although they were accepted a moment before; the answered token is accepted at once; only the new password signs in; another account keeps its password and its session; and after a restart - a store that starts empty - the earlier session is still refused.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_ChangePassword_EndsSessions()
        {
            const string email_Other = "xunit.userwebapi.other@example.com";
            const string password_New = "xunit-changed-password";

            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPITestUser? userWebAPITestUser_Other = await UserWebAPITestUser.CreateAsync(email_Other);
            Assert.NotNull(userWebAPITestUser_Other);

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

            DateTimeOffset dateTimeOffset_Earlier = DateTimeOffset.UtcNow.AddMinutes(-10);
            string tokenString_Earlier = userWebAPIHost.SecurityKeyManager.TokenString(UserWebAPITestUser.Email, dateTimeOffset_Earlier, dateTimeOffset_Earlier)!;
            string tokenString_Other = userWebAPIHost.SecurityKeyManager.TokenString(email_Other, dateTimeOffset_Earlier, dateTimeOffset_Earlier)!;

            string? tokenString_Presented = await LoginAsync(userWebAPIHost.HttpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString_Presented));

            // Accepted now, which also leaves the old moment remembered by the store.
            Assert.Equal(HttpStatusCode.OK, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, tokenString_Earlier));
            Assert.Equal(HttpStatusCode.OK, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, tokenString_Presented!));

            DateTimeOffset dateTimeOffset_Before = DateTimeOffset.UtcNow.AddMinutes(-1);
            string tokenString_Changed = await ChangePasswordAsync(userWebAPIHost.HttpClient, UserWebAPITestUser.Password, password_New, null);

            DateTimeOffset? dateTimeOffset_ValidFrom = await userWebAPITestUser.UserPostgreSQLConverter.GetSessionsValidFromAsync(UserWebAPITestUser.Email);
            Assert.NotNull(dateTimeOffset_ValidFrom);
            Assert.True(dateTimeOffset_ValidFrom > dateTimeOffset_Before);

            Assert.Equal(HttpStatusCode.OK, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, tokenString_Changed));

            foreach (string tokenString in (string[])[tokenString_Presented!, tokenString_Earlier])
            {
                Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, tokenString));
                Assert.Equal(HttpStatusCode.Unauthorized, (await userWebAPIHost.HttpClient.GetAsync("user/secure-data")).StatusCode);

                using HttpResponseMessage httpResponseMessage = await userWebAPIHost.HttpClient.PostAsync("user/session/refresh", EmptyJsonContent());
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
                Assert.Empty(await httpResponseMessage.Content.ReadAsStringAsync());
            }

            Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusCodeAsync(userWebAPIHost.HttpClient, UserWebAPITestUser.Email, UserWebAPITestUser.Password));
            Assert.Equal(HttpStatusCode.OK, await LoginStatusCodeAsync(userWebAPIHost.HttpClient, UserWebAPITestUser.Email, password_New));

            Assert.True(await IsPasswordStoredAsync(userWebAPITestUser, email_Other, UserWebAPITestUser.Password));
            Assert.Null(await userWebAPITestUser.UserPostgreSQLConverter.GetSessionsValidFromAsync(email_Other));
            Assert.Equal(HttpStatusCode.OK, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, tokenString_Other));

            // A restart: a store with nothing remembered reads the moment from the database.
            SessionValidityStore sessionValidityStore = new(new UserSessionsValidFromProvider(userWebAPITestUser.UserPostgreSQLConverter));
            Assert.Equal(SessionValidity.Ended, await sessionValidityStore.SessionValidityAsync(UserWebAPITestUser.Email, dateTimeOffset_Earlier));

            // A new host has new keys, so the earlier session is signed again with its own times.
            await using UserWebAPIHost userWebAPIHost_Restarted = await UserWebAPIHost.CreateAsync();
            string tokenString_Restarted = userWebAPIHost_Restarted.SecurityKeyManager.TokenString(UserWebAPITestUser.Email, dateTimeOffset_Earlier, dateTimeOffset_Earlier)!;
            Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusCodeAsync(userWebAPIHost_Restarted.HttpClient, tokenString_Restarted));
        }

        /// <summary>
        /// Tests that a password change ends the account's personal access tokens when the request does not send the choice or sends it ticked, and keeps them when it is unticked.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_ChangePassword_AccessTokens()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

            string? tokenString = await LoginAsync(userWebAPIHost.HttpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(userWebAPIHost.HttpClient, tokenString!);

            string password_Current = UserWebAPITestUser.Password;
            foreach ((bool? endAccessTokens, string password, bool isKept) in new (bool?, string, bool)[] { (null, "xunit-first-password", false), (true, "xunit-second-password", false), (false, "xunit-third-password", true) })
            {
                (string accessTokenString, _) = await CreateAccessTokenAsync(userWebAPIHost.HttpClient, "xUnit password", null);

                SetBearer(userWebAPIHost.HttpClient, await ChangePasswordAsync(userWebAPIHost.HttpClient, password_Current, password, endAccessTokens));
                password_Current = password;

                string? email = await userWebAPIHost.AccessTokenValidator.EmailAsync("Bearer " + accessTokenString, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead);
                Assert.Equal(isKept ? UserWebAPITestUser.Email : null, email);
            }
        }

        /// <summary>
        /// Tests that <see cref="Create.TokenString"/> writes the issue time the session check reads: the present one by default, and the one passed by a password change. Needs no database.
        /// </summary>
        [Fact]
        public void TokenString_IssuedAt()
        {
            SecurityKeyManager securityKeyManager = new();
            securityKeyManager.Generate();

            JwtSecurityToken jwtSecurityToken = ReadToken(securityKeyManager.TokenString("xunit.issuedat@example.com"));
            Assert.True(jwtSecurityToken.Payload.ContainsKey(JwtRegisteredClaimNames.Iat));
            Assert.InRange(jwtSecurityToken.IssuedAt, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddSeconds(1));

            DateTimeOffset issuedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddSeconds(30).ToUnixTimeSeconds());
            Assert.Equal(issuedAt.UtcDateTime, ReadToken(securityKeyManager.TokenString("xunit.issuedat@example.com", issuedAt, issuedAt)).IssuedAt);
        }

        /// <summary>
        /// Tests which time of a token the session check compares: the sign-in time, so a session signed in before the moment stays refused although a refresh gave it a later issue time; the issue time for a token without one. Needs no database.
        /// </summary>
        [Fact]
        public async Task UserController_Session_ComparesSignInTime()
        {
            DateTimeOffset dateTimeOffset = DateTimeOffset.UtcNow;
            UserWebAPISessionsValidFromProvider userWebAPISessionsValidFromProvider = new() { ValidFrom = dateTimeOffset.AddMinutes(-1) };

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(userWebAPISessionsValidFromProvider);

            SecurityKeyManager securityKeyManager = userWebAPIHost.SecurityKeyManager;
            const string email = "xunit.signintime@example.com";

            // Signed in before the moment, refreshed after it.
            string tokenString_Refreshed = securityKeyManager.TokenString(email, dateTimeOffset.AddMinutes(-2), dateTimeOffset)!;
            Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, tokenString_Refreshed));
            using HttpResponseMessage httpResponseMessage = await userWebAPIHost.HttpClient.PostAsync("user/session/refresh", EmptyJsonContent());
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);

            Assert.Equal(HttpStatusCode.OK, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, securityKeyManager.TokenString(email, dateTimeOffset)!));
            Assert.Equal(HttpStatusCode.OK, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, securityKeyManager.TokenString(email)!));
            Assert.Equal(HttpStatusCode.Unauthorized, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, securityKeyManager.TokenString(email, issuedAt: dateTimeOffset.AddMinutes(-2))!));
        }

        /// <summary>
        /// Tests that a session whose moment cannot be read is refused with 503 rather than 401, which the web pages take as a spent session, and that the provider of the user database throws rather than answering null without connection data. Needs no database.
        /// </summary>
        [Fact]
        public async Task UserController_Session_Unavailable()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(new UserWebAPISessionsValidFromProvider { Fails = true });

            Assert.Equal(HttpStatusCode.Unauthorized, (await userWebAPIHost.HttpClient.GetAsync("user/session")).StatusCode);

            string tokenString = userWebAPIHost.SecurityKeyManager.TokenString("xunit.unavailable@example.com", DateTimeOffset.UtcNow)!;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await SessionStatusCodeAsync(userWebAPIHost.HttpClient, tokenString));
            using HttpResponseMessage httpResponseMessage = await userWebAPIHost.HttpClient.PostAsync("user/session/refresh", EmptyJsonContent());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, httpResponseMessage.StatusCode);

            UserSessionsValidFromProvider userSessionsValidFromProvider = new(new UserPostgreSQLConverter(null));
            await Assert.ThrowsAsync<InvalidOperationException>(() => userSessionsValidFromProvider.SessionsValidFromAsync("xunit.unavailable@example.com"));
        }

        /// <summary>
        /// Tests the provider against a database of its own: a users table without the <c>sessions_valid_from</c> column, as between a deployment and the first write, answers null; a database without the table throws.
        /// <para>Creates and drops the database <c>digi_xunit_sessions_unmigrated</c>. Returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable, or when its account may not create a database.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserSessionsValidFromProvider_Unmigrated()
        {
            const string database = "digi_xunit_sessions_unmigrated";

            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser?.UserPostgreSQLConverter.ConnectionData is not ConnectionData connectionData)
            {
                return;
            }

            ConnectionData connectionData_Unmigrated = new(connectionData, database);

            await using NpgsqlConnection npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData)!;
            await npgsqlConnection.OpenAsync();

            try
            {
                await ExecuteAsync(npgsqlConnection, $"DROP DATABASE IF EXISTS {database} WITH (FORCE);");
                await ExecuteAsync(npgsqlConnection, $"CREATE DATABASE {database};");
            }
            catch (PostgresException postgresException) when (postgresException.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                return;
            }

            try
            {
                UserSessionsValidFromProvider userSessionsValidFromProvider = new(new UserPostgreSQLConverter(connectionData_Unmigrated));
                await Assert.ThrowsAsync<PostgresException>(() => userSessionsValidFromProvider.SessionsValidFromAsync(UserWebAPITestUser.Email));

                await using (NpgsqlConnection npgsqlConnection_Unmigrated = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_Unmigrated)!)
                {
                    await npgsqlConnection_Unmigrated.OpenAsync();
                    await ExecuteAsync(npgsqlConnection_Unmigrated, "CREATE TABLE users (email TEXT);");
                }

                Assert.Null(await userSessionsValidFromProvider.SessionsValidFromAsync(UserWebAPITestUser.Email));
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, $"DROP DATABASE IF EXISTS {database} WITH (FORCE);");
            }

            static async Task ExecuteAsync(NpgsqlConnection npgsqlConnection, string commandText)
            {
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
            }
        }

        /// <summary>
        /// Posts a password change and asserts it is accepted, answering the new session token.
        /// </summary>
        private static async Task<string> ChangePasswordAsync(HttpClient httpClient, string currentPassword, string newPassword, bool? endAccessTokens)
        {
            using HttpResponseMessage httpResponseMessage = await PostPasswordAsync(httpClient, currentPassword, newPassword, endAccessTokens);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);

            string? tokenString = await TokenFromResponseAsync(httpResponseMessage);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));

            return tokenString!;
        }

        /// <summary>
        /// Posts a password change and returns only its status code, for the changes that are expected to be refused.
        /// </summary>
        private static async Task<HttpStatusCode> ChangePasswordStatusCodeAsync(HttpClient httpClient, string? currentPassword, string? newPassword)
        {
            using HttpResponseMessage httpResponseMessage = await PostPasswordAsync(httpClient, currentPassword, newPassword, null);
            return httpResponseMessage.StatusCode;
        }

        /// <summary>
        /// Posts a password change as JSON; a null choice about the access tokens is not sent at all.
        /// </summary>
        private static async Task<HttpResponseMessage> PostPasswordAsync(HttpClient httpClient, string? currentPassword, string? newPassword, bool? endAccessTokens)
        {
            JsonObject jsonObject = new()
            {
                ["CurrentPassword"] = currentPassword,
                ["NewPassword"] = newPassword
            };

            if (endAccessTokens is not null)
            {
                jsonObject["EndAccessTokens"] = endAccessTokens.Value;
            }

            return await httpClient.PostAsync("user/password/change", new StringContent(jsonObject.ToJsonString(), Encoding.UTF8, "application/json"));
        }

        /// <summary>
        /// Sets the bearer token and returns the status code of <c>user/session</c> for it.
        /// </summary>
        private static async Task<HttpStatusCode> SessionStatusCodeAsync(HttpClient httpClient, string tokenString)
        {
            SetBearer(httpClient, tokenString);

            using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync("user/session");
            return httpResponseMessage.StatusCode;
        }

        /// <summary>
        /// Says whether the stored credential of an account is the one of the given password.
        /// </summary>
        private static async Task<bool> IsPasswordStoredAsync(UserWebAPITestUser userWebAPITestUser, string email, string password)
        {
            UserCredential? userCredential = await userWebAPITestUser.UserPostgreSQLConverter.GetUserCredentialAsync(email);
            return userCredential.IsPasswordValid(password);
        }
    }
}
