using DiGi.User.Classes;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the refusals of <c>user/accesstokens</c>, none of which reach the database: without a session all three verbs answer 401, and so does a personal access token in place of the session (a token can never manage tokens); with a session, the subject header of an AI model answers 403 on all three verbs; a blank or too long name, a lifetime of 0 or above the maximum, an unknown scope, and a revoke without an identifier each answer 400.
        /// </summary>
        [Fact]
        public async Task UserController_AccessTokens_Refusals()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(new UserWebAPISessionsValidFromProvider());

            Assert.Equal(HttpStatusCode.Unauthorized, (await userWebAPIHost.HttpClient.GetAsync("user/accesstokens")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Claude", 30, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await userWebAPIHost.HttpClient.DeleteAsync($"user/accesstokens?id={Guid.NewGuid()}")).StatusCode);

            SetBearer(userWebAPIHost.HttpClient, Create.UserAccessTokenString());
            Assert.Equal(HttpStatusCode.Unauthorized, (await userWebAPIHost.HttpClient.GetAsync("user/accesstokens")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Claude", 30, null)).StatusCode);

            SetBearer(userWebAPIHost.HttpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.accesstokens.refusals@example.com")!);

            // A model never reads, creates or revokes a token.
            userWebAPIHost.HttpClient.DefaultRequestHeaders.Add(Constants.Session.SubjectHeaderName, "Assistant");
            Assert.Equal(HttpStatusCode.Forbidden, (await userWebAPIHost.HttpClient.GetAsync("user/accesstokens")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Claude", 30, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await userWebAPIHost.HttpClient.DeleteAsync($"user/accesstokens?id={Guid.NewGuid()}")).StatusCode);
            userWebAPIHost.HttpClient.DefaultRequestHeaders.Remove(Constants.Session.SubjectHeaderName);

            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "   ", 30, null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, new string('a', Constants.AccessToken.NameMaxLength + 1), 30, null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Clau\nde", 30, null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Claude", 0, null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Claude", Constants.AccessToken.LifetimeDays_Maximum + 1, null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Claude", 30, "admin")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Claude", Constants.AccessToken.LifetimeDays_Maximum_NodeRun + 1, DiGi.WebAPI.Constants.AccessTokenScope.NodeRun)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "Claude", 0, DiGi.WebAPI.Constants.AccessTokenScope.NodeRun)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await userWebAPIHost.HttpClient.DeleteAsync("user/accesstokens")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await userWebAPIHost.HttpClient.DeleteAsync("user/accesstokens?id=not-a-guid")).StatusCode);
        }

        /// <summary>
        /// Tests the personal access token helpers: <see cref="Create.UserAccessTokenString"/> writes the prefix and 256 random bits as unpadded Base64url, different every call; <see cref="Query.AccessTokenHash(string?)"/> is lowercase-hex SHA-256 (the "abc" test vector); <see cref="Query.AccessTokenString(string?)"/> reads only a prefixed bearer value, never a session JWT or another scheme.
        /// </summary>
        [Fact]
        public void AccessToken_Helpers()
        {
            string accessTokenString = Create.UserAccessTokenString();
            Assert.StartsWith(Constants.AccessToken.Prefix, accessTokenString, StringComparison.Ordinal);
            Assert.Equal(Constants.AccessToken.Prefix.Length + 43, accessTokenString.Length);
            Assert.Matches("^[A-Za-z0-9_-]+$", accessTokenString[Constants.AccessToken.Prefix.Length..]);
            Assert.NotEqual(accessTokenString, Create.UserAccessTokenString());

            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Query.AccessTokenHash("abc"));
            Assert.Null(Query.AccessTokenHash(" "));

            Assert.Equal(accessTokenString, Query.AccessTokenString("Bearer " + accessTokenString));
            Assert.Equal(accessTokenString, Query.AccessTokenString("bearer  " + accessTokenString + " "));
            Assert.Null(Query.AccessTokenString("Bearer eyJhbGciOiJIUzI1NiJ9.e30.x"));
            Assert.Null(Query.AccessTokenString("Basic " + accessTokenString));
            Assert.Null(Query.AccessTokenString("Bearer " + Constants.AccessToken.Prefix));
            Assert.Null(Query.AccessTokenString(null));
        }

        /// <summary>
        /// Verifies that <see cref="UserAccessToken"/> carries every member through the constructor, a JSON round trip and the copy constructor, revoked and not revoked, and passes <c>SerializationCheck</c>.
        /// </summary>
        [Fact]
        public void UserAccessToken_Serialization()
        {
            Guid id = Guid.NewGuid();
            DateTimeOffset createdAt = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
            UserAccessToken userAccessToken = new(id, "Claude", "gis.ortoarea.read", createdAt, createdAt.AddDays(90), createdAt.AddDays(1));

            UserAccessToken userAccessToken_Copy = new(userAccessToken);
            Assert.Equal(id, userAccessToken_Copy.Id);
            Assert.Equal("Claude", userAccessToken_Copy.Name);
            Assert.Equal("gis.ortoarea.read", userAccessToken_Copy.Scope);
            Assert.Equal(createdAt, userAccessToken_Copy.CreatedAt);
            Assert.Equal(createdAt.AddDays(90), userAccessToken_Copy.ExpiresAt);
            Assert.Equal(createdAt.AddDays(1), userAccessToken_Copy.RevokedAt);

            UserAccessToken? userAccessToken_Json = new(JsonNode.Parse(Core.Convert.ToSystem_String(userAccessToken)!) as JsonObject);
            Assert.Equal(id, userAccessToken_Json.Id);
            Assert.Equal("Claude", userAccessToken_Json.Name);
            Assert.Equal("gis.ortoarea.read", userAccessToken_Json.Scope);
            Assert.Equal(createdAt, userAccessToken_Json.CreatedAt);
            Assert.Equal(createdAt.AddDays(90), userAccessToken_Json.ExpiresAt);
            Assert.Equal(createdAt.AddDays(1), userAccessToken_Json.RevokedAt);

            Core.xUnit.Query.SerializationCheck(userAccessToken);
            Core.xUnit.Query.SerializationCheck(new UserAccessToken(id, null, "gis.ortoarea.read", createdAt, createdAt.AddDays(90), null));
            Assert.Null(new UserAccessToken(new UserAccessToken(id, null, "s", createdAt, createdAt, null)).RevokedAt);
        }

        /// <summary>
        /// Tests the whole life of a personal access token through the HTTP routes and the validator other extensions use: a session creates it and sees the secret once; the list shows it without the secret; the validator resolves it to its owner for its scope and refuses another scope; the token itself cannot list tokens; revoking it makes the validator refuse it, and revoking it again or revoking an unknown identifier answers 404.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_AccessTokens_RoundTrip()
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

            using HttpResponseMessage httpResponseMessage_Create = await PostAccessTokenAsync(userWebAPIHost.HttpClient, "  xUnit  ", 7, null);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Create.StatusCode);
            JsonObject? jsonObject_Create = JsonNode.Parse(await httpResponseMessage_Create.Content.ReadAsStringAsync()) as JsonObject;
            Assert.NotNull(jsonObject_Create);
            string? accessTokenString = jsonObject_Create["Token"]?.GetValue<string>();
            Assert.NotNull(accessTokenString);
            UserAccessToken userAccessToken = new(jsonObject_Create["AccessToken"] as JsonObject);
            Assert.Equal("xUnit", userAccessToken.Name);
            Assert.Equal(DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead, userAccessToken.Scope);
            Assert.InRange((userAccessToken.ExpiresAt - userAccessToken.CreatedAt).TotalDays, 6.99, 7.01);

            using HttpResponseMessage httpResponseMessage_List = await userWebAPIHost.HttpClient.GetAsync("user/accesstokens");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_List.StatusCode);
            string json_List = await httpResponseMessage_List.Content.ReadAsStringAsync();
            Assert.Contains(userAccessToken.Id.ToString(), json_List, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(accessTokenString, json_List, StringComparison.Ordinal);

            string authorizationHeader = "Bearer " + accessTokenString;
            Assert.Equal(UserWebAPITestUser.Email, await userWebAPIHost.AccessTokenValidator.EmailAsync(authorizationHeader, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead));
            Assert.Null(await userWebAPIHost.AccessTokenValidator.EmailAsync(authorizationHeader, "other.scope"));
            Assert.Null(await userWebAPIHost.AccessTokenValidator.EmailAsync("Bearer " + tokenString, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead));

            SetBearer(userWebAPIHost.HttpClient, accessTokenString);
            Assert.Equal(HttpStatusCode.Unauthorized, (await userWebAPIHost.HttpClient.GetAsync("user/accesstokens")).StatusCode);

            SetBearer(userWebAPIHost.HttpClient, tokenString!);
            Assert.Equal(HttpStatusCode.OK, (await userWebAPIHost.HttpClient.DeleteAsync($"user/accesstokens?id={userAccessToken.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await userWebAPIHost.HttpClient.DeleteAsync($"user/accesstokens?id={userAccessToken.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await userWebAPIHost.HttpClient.DeleteAsync($"user/accesstokens?id={Guid.NewGuid()}")).StatusCode);

            Assert.Null(await userWebAPIHost.AccessTokenValidator.EmailAsync(authorizationHeader, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead));
        }

        /// <summary>
        /// Tests creating and using a personal access token of scope <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRead"/>: a session creates it, the list shows it with that scope, and the validator resolves it for <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRead"/> while refusing it for <see cref="DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead"/> - and the other way round for a token created without a scope, which stays an <see cref="DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead"/> token.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_AccessTokens_NodeRead()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

            string? sessionToken = await LoginAsync(userWebAPIHost.HttpClient);
            Assert.False(string.IsNullOrWhiteSpace(sessionToken));
            SetBearer(userWebAPIHost.HttpClient, sessionToken!);

            (string accessTokenString_NodeRead, UserAccessToken userAccessToken_NodeRead) = await CreateAccessTokenAsync(userWebAPIHost.HttpClient, "xUnit node.read", DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);
            Assert.Equal(DiGi.WebAPI.Constants.AccessTokenScope.NodeRead, userAccessToken_NodeRead.Scope);

            using HttpResponseMessage httpResponseMessage_List = await userWebAPIHost.HttpClient.GetAsync("user/accesstokens");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_List.StatusCode);
            JsonArray? jsonArray = JsonNode.Parse(await httpResponseMessage_List.Content.ReadAsStringAsync()) as JsonArray;
            Assert.NotNull(jsonArray);
            JsonObject? jsonObject_Listed = jsonArray.OfType<JsonObject>().FirstOrDefault(jsonObject => string.Equals(jsonObject["Id"]?.GetValue<string>(), userAccessToken_NodeRead.Id.ToString(), StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(jsonObject_Listed);
            Assert.Equal(DiGi.WebAPI.Constants.AccessTokenScope.NodeRead, jsonObject_Listed["Scope"]?.GetValue<string>());

            string authorizationHeader_NodeRead = "Bearer " + accessTokenString_NodeRead;
            Assert.Equal(UserWebAPITestUser.Email, await userWebAPIHost.AccessTokenValidator.EmailAsync(authorizationHeader_NodeRead, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead));
            Assert.Null(await userWebAPIHost.AccessTokenValidator.EmailAsync(authorizationHeader_NodeRead, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead));

            (string accessTokenString_OrtoAreaRead, UserAccessToken userAccessToken_OrtoAreaRead) = await CreateAccessTokenAsync(userWebAPIHost.HttpClient, "xUnit ortoarea", null);
            Assert.Equal(DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead, userAccessToken_OrtoAreaRead.Scope);

            string authorizationHeader_OrtoAreaRead = "Bearer " + accessTokenString_OrtoAreaRead;
            Assert.Equal(UserWebAPITestUser.Email, await userWebAPIHost.AccessTokenValidator.EmailAsync(authorizationHeader_OrtoAreaRead, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead));
            Assert.Null(await userWebAPIHost.AccessTokenValidator.EmailAsync(authorizationHeader_OrtoAreaRead, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead));
        }

        /// <summary>
        /// Tests a token of scope <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRun"/> and the identity the validator answers (DiGi.User.WebAPI#9): it lives 30 days at most and when none is asked for; the identity carries the owner, the identifier, the name and the scope of a token of any accepted scope; an unknown, revoked, expired or not accepted token gives none; and <c>EmailAsync</c> still takes exactly one scope.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_AccessTokens_NodeRun()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

            string? sessionToken = await LoginAsync(userWebAPIHost.HttpClient);
            Assert.False(string.IsNullOrWhiteSpace(sessionToken));
            SetBearer(userWebAPIHost.HttpClient, sessionToken!);

            string nodeRead = DiGi.WebAPI.Constants.AccessTokenScope.NodeRead;
            string nodeRun = DiGi.WebAPI.Constants.AccessTokenScope.NodeRun;
            string[] scopes = [nodeRead, nodeRun];

            (string accessTokenString_NodeRun, UserAccessToken userAccessToken_NodeRun) = await CreateAccessTokenAsync(userWebAPIHost.HttpClient, "xUnit node.run", nodeRun);
            Assert.Equal(nodeRun, userAccessToken_NodeRun.Scope);
            Assert.InRange((userAccessToken_NodeRun.ExpiresAt - userAccessToken_NodeRun.CreatedAt).TotalDays, 29.99, 30.01);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAccessTokenAsync(userWebAPIHost.HttpClient, "xUnit long", 31, nodeRun)).StatusCode);

            using HttpResponseMessage httpResponseMessage_Default = await PostAccessTokenAsync(userWebAPIHost.HttpClient, "xUnit default", null, nodeRun);
            UserAccessToken userAccessToken_Default = new(JsonNode.Parse(await httpResponseMessage_Default.Content.ReadAsStringAsync())?["AccessToken"] as JsonObject);
            Assert.InRange((userAccessToken_Default.ExpiresAt - userAccessToken_Default.CreatedAt).TotalDays, 29.99, 30.01);

            (string accessTokenString_NodeRead, UserAccessToken userAccessToken_NodeRead) = await CreateAccessTokenAsync(userWebAPIHost.HttpClient, "xUnit node.read", nodeRead);

            DiGi.WebAPI.Interfaces.IAccessTokenValidator accessTokenValidator = userWebAPIHost.AccessTokenValidator;
            foreach ((string accessTokenString, UserAccessToken userAccessToken) in new[] { (accessTokenString_NodeRun, userAccessToken_NodeRun), (accessTokenString_NodeRead, userAccessToken_NodeRead) })
            {
                DiGi.WebAPI.Classes.AccessTokenIdentity? accessTokenIdentity = await accessTokenValidator.IdentityAsync("Bearer " + accessTokenString, scopes);
                Assert.NotNull(accessTokenIdentity);
                Assert.Equal((UserWebAPITestUser.Email, userAccessToken.Id, userAccessToken.Name, userAccessToken.Scope), (accessTokenIdentity.Email, accessTokenIdentity.Id, accessTokenIdentity.Name, (string?)accessTokenIdentity.Scope));
            }

            Assert.Null(await accessTokenValidator.IdentityAsync("Bearer " + accessTokenString_NodeRead, [nodeRun]));
            Assert.Null(await accessTokenValidator.IdentityAsync("Bearer " + accessTokenString_NodeRun, []));
            Assert.Null(await accessTokenValidator.IdentityAsync("Bearer " + Create.UserAccessTokenString(), scopes));
            Assert.Null(await accessTokenValidator.IdentityAsync("Bearer " + sessionToken, scopes));
            Assert.Null(await accessTokenValidator.IdentityAsync(null, scopes));
            Assert.Null(await accessTokenValidator.EmailAsync("Bearer " + accessTokenString_NodeRun, nodeRead));
            Assert.Equal(UserWebAPITestUser.Email, await accessTokenValidator.EmailAsync("Bearer " + accessTokenString_NodeRun, nodeRun));

            // The route makes no token that has already expired, so this one is stored directly.
            string accessTokenString_Expired = Create.UserAccessTokenString();
            DateTimeOffset createdAt = DateTimeOffset.UtcNow.AddDays(-2);
            Assert.True(await userWebAPITestUser.UserPostgreSQLConverter.InsertUserAccessTokenAsync(UserWebAPITestUser.Email, new UserAccessToken(Guid.NewGuid(), "xUnit expired", nodeRun, createdAt, createdAt.AddDays(1), null), Query.AccessTokenHash(accessTokenString_Expired), Constants.AccessToken.ActiveTokenCount_Maximum));
            Assert.Null(await accessTokenValidator.IdentityAsync("Bearer " + accessTokenString_Expired, scopes));

            Assert.Equal(HttpStatusCode.OK, (await userWebAPIHost.HttpClient.DeleteAsync($"user/accesstokens?id={userAccessToken_NodeRun.Id}")).StatusCode);
            Assert.Null(await accessTokenValidator.IdentityAsync("Bearer " + accessTokenString_NodeRun, scopes));
        }

        /// <summary>
        /// Posts a token request to <c>user/accesstokens</c> and returns the secret it answers once with, and the stored description.
        /// </summary>
        private static async Task<(string AccessTokenString, UserAccessToken UserAccessToken)> CreateAccessTokenAsync(HttpClient httpClient, string name, string? scope)
        {
            using HttpResponseMessage httpResponseMessage = await PostAccessTokenAsync(httpClient, name, 30, scope);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);

            JsonObject? jsonObject = JsonNode.Parse(await httpResponseMessage.Content.ReadAsStringAsync()) as JsonObject;
            Assert.NotNull(jsonObject);

            string? accessTokenString = jsonObject["Token"]?.GetValue<string>();
            Assert.NotNull(accessTokenString);

            return (accessTokenString!, new UserAccessToken(jsonObject["AccessToken"] as JsonObject));
        }

        /// <summary>
        /// Posts a token request to <c>user/accesstokens</c> as JSON.
        /// </summary>
        private static async Task<HttpResponseMessage> PostAccessTokenAsync(HttpClient httpClient, string? name, int? days, string? scope)
        {
            string json = JsonSerializer.Serialize(new { Name = name, Days = days, Scope = scope });
            return await httpClient.PostAsync("user/accesstokens", new StringContent(json, Encoding.UTF8, "application/json"));
        }
    }
}
