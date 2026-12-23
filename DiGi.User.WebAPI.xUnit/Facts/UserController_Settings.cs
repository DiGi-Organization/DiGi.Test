using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the refusals of <c>POST user/settings</c>, none of which reach the database: no token answers 401; with a token, a name longer than <see cref="Constants.Default.UserNameMaxLength"/>, a name holding a line break or a tab, and no body each answer 400.
        /// </summary>
        [Fact]
        public async Task UserController_Settings_Refusals()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(new UserWebAPISessionsValidFromProvider());

            Assert.Equal(HttpStatusCode.Unauthorized, (await PostSettingsAsync(userWebAPIHost.HttpClient, "Anna", "Nowak")).StatusCode);

            string? tokenString = userWebAPIHost.SecurityKeyManager.TokenString("xunit.settings.refusals@example.com");
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(userWebAPIHost.HttpClient, tokenString!);

            Assert.Equal(HttpStatusCode.BadRequest, (await PostSettingsAsync(userWebAPIHost.HttpClient, new string('a', Constants.Default.UserNameMaxLength + 1), "Nowak")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostSettingsAsync(userWebAPIHost.HttpClient, "Anna", "No\nwak")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostSettingsAsync(userWebAPIHost.HttpClient, "An\tna", "Nowak")).StatusCode);

            using HttpResponseMessage httpResponseMessage_NoBody = await userWebAPIHost.HttpClient.PostAsync("user/settings", new StringContent(string.Empty, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_NoBody.StatusCode);
        }

        /// <summary>
        /// Tests that <c>POST user/settings</c> changes the names of the user the token names and answers the stored record: names are trimmed, a blank one is cleared, the level is left as it was, and <c>user/secure-data</c> reads the same names back. A user that does not exist answers 404.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// </summary>
        [Fact]
        public async Task UserController_Settings_RoundTrip()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await userWebAPITestUser.UserPostgreSQLConverter.InsertAsync([new User.Classes.User(UserWebAPITestUser.Email) { FirstName = "xUnit", LastName = "UserWebAPI", Level = (int)Enums.UserLevel.Admin }]);

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

            string? tokenString = await LoginAsync(userWebAPIHost.HttpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(userWebAPIHost.HttpClient, tokenString!);

            using HttpResponseMessage httpResponseMessage = await PostSettingsAsync(userWebAPIHost.HttpClient, "  Ada ", "   ");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            AssertNames(await httpResponseMessage.Content.ReadAsStringAsync(), "Ada", null);

            using HttpResponseMessage httpResponseMessage_Read = await userWebAPIHost.HttpClient.GetAsync("user/secure-data");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Read.StatusCode);
            AssertNames(await httpResponseMessage_Read.Content.ReadAsStringAsync(), "Ada", null);

            User.Classes.User? user = await userWebAPITestUser.UserPostgreSQLConverter.GetUserByEmailAsync(UserWebAPITestUser.Email);
            Assert.NotNull(user);
            Assert.Equal((int)Enums.UserLevel.Admin, user.Level);

            SetBearer(userWebAPIHost.HttpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.settings.nobody@example.com")!);
            Assert.Equal(HttpStatusCode.NotFound, (await PostSettingsAsync(userWebAPIHost.HttpClient, "Ada", "Lovelace")).StatusCode);
        }

        /// <summary>
        /// Tests <see cref="Query.TryGetUserName(string?, out string?)"/>: trimmed, blank cleared to null, the length limit inclusive, control characters refused.
        /// </summary>
        [Fact]
        public void Query_TryGetUserName()
        {
            Assert.True(Query.TryGetUserName("  Ada ", out string? userName));
            Assert.Equal("Ada", userName);

            Assert.True(Query.TryGetUserName(null, out userName));
            Assert.Null(userName);
            Assert.True(Query.TryGetUserName(" \t ", out userName));
            Assert.Null(userName);

            Assert.True(Query.TryGetUserName(new string('a', Constants.Default.UserNameMaxLength), out userName));
            Assert.False(Query.TryGetUserName(new string('a', Constants.Default.UserNameMaxLength + 1), out userName));
            Assert.Null(userName);

            Assert.False(Query.TryGetUserName("Ada\r\nLovelace", out _));
            Assert.True(Query.TryGetUserName("Zoë Ó'Brien-Łukasz", out userName));
            Assert.Equal("Zoë Ó'Brien-Łukasz", userName);
        }

        /// <summary>
        /// Posts a settings change with the given names.
        /// </summary>
        private static async Task<HttpResponseMessage> PostSettingsAsync(HttpClient httpClient, string? firstName, string? lastName)
        {
            string json = JsonSerializer.Serialize(new { FirstName = firstName, LastName = lastName });
            return await httpClient.PostAsync("user/settings", new StringContent(json, Encoding.UTF8, "application/json"));
        }

        /// <summary>
        /// Asserts the first and last name of a user record answered by the service, as one object or a one element collection.
        /// </summary>
        private static void AssertNames(string json, string? firstName, string? lastName)
        {
            using JsonDocument jsonDocument = JsonDocument.Parse(json);
            JsonElement jsonElement = jsonDocument.RootElement.ValueKind == JsonValueKind.Array ? jsonDocument.RootElement[0] : jsonDocument.RootElement;

            Assert.Equal(firstName, jsonElement.TryGetProperty("FirstName", out JsonElement jsonElement_FirstName) && jsonElement_FirstName.ValueKind == JsonValueKind.String ? jsonElement_FirstName.GetString() : null);
            Assert.Equal(lastName, jsonElement.TryGetProperty("LastName", out JsonElement jsonElement_LastName) && jsonElement_LastName.ValueKind == JsonValueKind.String ? jsonElement_LastName.GetString() : null);
        }
    }
}
