using DiGi.User.Classes;
using DiGi.User.Enums;
using System;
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
        /// Tests who may call the <c>user/models</c> routes and <c>user/assistantaccess</c>; no refusal reaches the database. Without a session and with a personal access token every route answers 401. With the header of an AI model every route answers 403 <c>NotForModels</c>, the list included, also from a fresh session. A session that is not fresh - signed in too long ago, or before the time was recorded - gets 403 <c>SessionNotFresh</c> on the four routes that change a connection.
        /// </summary>
        [Fact]
        public async Task UserController_Models_WhoMayCall()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(new UserWebAPISessionsValidFromProvider());
            HttpClient httpClient = userWebAPIHost.HttpClient;

            string path = $"user/models/{Guid.NewGuid()}";
            (HttpMethod HttpMethod, string Path, object? Body)[] requests_Fresh =
            [
                (HttpMethod.Post, "user/models", CloudBody("Claude")),
                (HttpMethod.Post, $"{path}/update", CloudBody("Claude")),
                (HttpMethod.Post, $"{path}/default", new { }),
                (HttpMethod.Delete, $"user/models?id={Guid.NewGuid()}", null),
            ];
            (HttpMethod HttpMethod, string Path, object? Body)[] requests_Session =
            [
                (HttpMethod.Post, $"{path}/status", new { TestResult = 1 }),
                (HttpMethod.Get, $"{path}/secret", null),
            ];
            (HttpMethod HttpMethod, string Path, object? Body)[] requests_Read =
            [
                (HttpMethod.Get, "user/assistantaccess", null),
            ];
            (HttpMethod HttpMethod, string Path, object? Body)[] requests = [.. requests_Fresh, .. requests_Session, .. requests_Read];

            foreach ((HttpMethod httpMethod, string path_Request, object? body) in requests)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(httpMethod, path_Request, body)).StatusCode);
            }

            SetBearer(httpClient, Create.UserAccessTokenString());
            foreach ((HttpMethod httpMethod, string path_Request, object? body) in requests)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(httpMethod, path_Request, body)).StatusCode);
            }

            foreach (DateTimeOffset? authenticatedAt in new DateTimeOffset?[] { null, DateTimeOffset.UtcNow.AddMinutes(-DiGi.WebAPI.Constants.Session.FreshMinutes - 1) })
            {
                SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.models.who@example.com", authenticatedAt)!);
                foreach ((HttpMethod httpMethod, string path_Request, object? body) in requests_Fresh)
                {
                    await AssertForbiddenAsync(await SendAsync(httpMethod, path_Request, body), "SessionNotFresh");
                }
            }

            SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.models.who@example.com", DateTimeOffset.UtcNow)!);
            httpClient.DefaultRequestHeaders.Add(Constants.Session.SubjectHeaderName, "Assistant");
            (HttpMethod HttpMethod, string Path, object? Body)[] requests_Subject = [.. requests_Fresh, .. requests_Session, (HttpMethod.Get, "user/models", null)];
            foreach ((HttpMethod httpMethod, string path_Request, object? body) in requests_Subject)
            {
                await AssertForbiddenAsync(await SendAsync(httpMethod, path_Request, body), "NotForModels");
            }

            async Task<HttpResponseMessage> SendAsync(HttpMethod httpMethod, string path_Request, object? body)
            {
                return await SendModelAsync(httpClient, httpMethod, path_Request, body);
            }

            static async Task AssertForbiddenAsync(HttpResponseMessage httpResponseMessage, string reason)
            {
                Assert.Equal(HttpStatusCode.Forbidden, httpResponseMessage.StatusCode);
                Assert.Contains($"\"{reason}\"", await httpResponseMessage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Tests the values the <c>user/models</c> routes refuse with 400 before the database is reached: a missing or empty identifier, a blank, too long or multi-line name, a missing or too long model, an unknown kind, a cloud service without a name or a key or with a machine, an own computer without a machine or with a key or a service, every malformed part of an encrypted key, a hint that shows more than four characters, an unknown test result, and a status key missing its nonce. Every <c>POST</c> route of the group also refuses a body that is not JSON with 415.
        /// </summary>
        [Fact]
        public async Task UserController_Models_InvalidValues()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(new UserWebAPISessionsValidFromProvider());
            HttpClient httpClient = userWebAPIHost.HttpClient;
            SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.models.invalid@example.com", DateTimeOffset.UtcNow)!);

            string nonce = System.Convert.ToBase64String(new byte[Constants.UserModel.KeyNonceByteCount]);
            string encrypted = System.Convert.ToBase64String(new byte[Constants.UserModel.KeyTagByteCount + 20]);
            object key = new { Encrypted = encrypted, Nonce = nonce, Version = 1, Hint = "x7Qa" };
            Guid id = Guid.NewGuid();

            object[] bodies =
            [
                new { Kind = 1, Name = "a", Provider = "Anthropic", Model = "m", Key = key },
                new { Id = Guid.Empty, Kind = 1, Name = "a", Provider = "Anthropic", Model = "m", Key = key },
                new { Id = id, Kind = 1, Name = "  ", Provider = "Anthropic", Model = "m", Key = key },
                new { Id = id, Kind = 1, Name = new string('a', Constants.UserModel.NameMaxLength + 1), Provider = "Anthropic", Model = "m", Key = key },
                new { Id = id, Kind = 1, Name = "a\nb", Provider = "Anthropic", Model = "m", Key = key },
                new { Id = id, Kind = 1, Name = "a", Provider = "Anthropic", Key = key },
                new { Id = id, Kind = 1, Name = "a", Provider = "Anthropic", Model = new string('m', Constants.UserModel.ModelMaxLength + 1), Key = key },
                new { Id = id, Kind = 0, Name = "a", Provider = "Anthropic", Model = "m", Key = key },
                new { Id = id, Kind = 3, Name = "a", Provider = "Anthropic", Model = "m", Key = key },
                new { Id = id, Kind = 1, Name = "a", Model = "m", Key = key },
                new { Id = id, Kind = 1, Name = "a", Provider = "Anthropic", Model = "m" },
                new { Id = id, Kind = 1, Name = "a", Provider = "Anthropic", Model = "m", Key = key, NodeId = Guid.NewGuid() },
                new { Id = id, Kind = 2, Name = "a", Model = "m" },
                new { Id = id, Kind = 2, Name = "a", Model = "m", NodeId = Guid.Empty },
                new { Id = id, Kind = 2, Name = "a", Model = "m", NodeId = Guid.NewGuid(), Key = key },
                new { Id = id, Kind = 2, Name = "a", Model = "m", NodeId = Guid.NewGuid(), Provider = "Anthropic" },
            ];
            foreach (object body in bodies)
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, HttpMethod.Post, "user/models", body);
                Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.BadRequest, $"{httpResponseMessage.StatusCode}: {JsonSerializer.Serialize(body)}");
            }

            object[] keys =
            [
                new { Nonce = nonce, Version = 1, Hint = "x7Qa" },
                new { Encrypted = encrypted, Version = 1, Hint = "x7Qa" },
                new { Encrypted = "sk-ant-not-base64!", Nonce = nonce, Version = 1, Hint = "x7Qa" },
                new { Encrypted = System.Convert.ToBase64String(new byte[Constants.UserModel.KeyTagByteCount]), Nonce = nonce, Version = 1, Hint = "x7Qa" },
                new { Encrypted = System.Convert.ToBase64String(new byte[Constants.UserModel.KeyEncryptedByteCount_Maximum + 1]), Nonce = nonce, Version = 1, Hint = "x7Qa" },
                new { Encrypted = encrypted, Nonce = System.Convert.ToBase64String(new byte[11]), Version = 1, Hint = "x7Qa" },
                new { Encrypted = encrypted, Nonce = System.Convert.ToBase64String(new byte[13]), Version = 1, Hint = "x7Qa" },
                new { Encrypted = encrypted, Nonce = nonce, Version = 0, Hint = "x7Qa" },
                new { Encrypted = encrypted, Nonce = nonce, Version = 40000, Hint = "x7Qa" },
                new { Encrypted = encrypted, Nonce = nonce, Version = 1 },
                new { Encrypted = encrypted, Nonce = nonce, Version = 1, Hint = "5x7Qa" },
            ];
            foreach (object key_Invalid in keys)
            {
                string json = JsonSerializer.Serialize(key_Invalid);
                using HttpResponseMessage httpResponseMessage_Create = await SendModelAsync(httpClient, HttpMethod.Post, "user/models", new { Id = id, Kind = 1, Name = "a", Provider = "Anthropic", Model = "m", Key = key_Invalid });
                Assert.True(httpResponseMessage_Create.StatusCode == HttpStatusCode.BadRequest, $"create {httpResponseMessage_Create.StatusCode}: {json}");

                using HttpResponseMessage httpResponseMessage_Update = await SendModelAsync(httpClient, HttpMethod.Post, $"user/models/{id}/update", new { Name = "a", Model = "m", Key = key_Invalid });
                Assert.True(httpResponseMessage_Update.StatusCode == HttpStatusCode.BadRequest, $"update {httpResponseMessage_Update.StatusCode}: {json}");
            }

            foreach (object body in new object[] { new { TestResult = 0 }, new { TestResult = 6 }, new { Key = new { Encrypted = encrypted, Version = 1, Hint = "x7Qa" } } })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await SendModelAsync(httpClient, HttpMethod.Post, $"user/models/{id}/status", body)).StatusCode);
            }

            foreach (string path in new[] { "user/models", $"user/models/{id}/update", $"user/models/{id}/default", $"user/models/{id}/status" })
            {
                using HttpResponseMessage httpResponseMessage = await httpClient.PostAsync(path, new StringContent("hello", Encoding.UTF8, "text/plain"));
                Assert.Equal(HttpStatusCode.UnsupportedMediaType, httpResponseMessage.StatusCode);
            }

            Assert.Equal(HttpStatusCode.BadRequest, (await SendModelAsync(httpClient, HttpMethod.Delete, "user/models", null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await SendModelAsync(httpClient, HttpMethod.Delete, $"user/models?id={Guid.Empty}", null)).StatusCode);
        }

        /// <summary>
        /// Tests the life of a connection through the HTTP routes after a real sign-in: it is added and listed without its encrypted key; a taken name answers 409; the secret route returns exactly what was stored and forbids caching; a test result and the default are stored and shown, and the default can be taken away; the key is replaced; another account gets 404 from every route and an empty list; after deletion each route answers 404. The assistant access is Off at first and follows the stored value.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_Models_RoundTrip()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();
            HttpClient httpClient = userWebAPIHost.HttpClient;

            string? tokenString = await LoginAsync(httpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(httpClient, tokenString!);

            Assert.Equal(AssistantAccess.Off, await AssistantAccessAsync());
            Assert.True(await userWebAPITestUser.UserPostgreSQLConverter.SetAssistantAccessAsync(UserWebAPITestUser.Email, AssistantAccess.OwnModels));
            Assert.Equal(AssistantAccess.OwnModels, await AssistantAccessAsync());

            Guid id = Guid.NewGuid();
            string encrypted = System.Convert.ToBase64String(Guid.NewGuid().ToByteArray()) + System.Convert.ToBase64String(Guid.NewGuid().ToByteArray());
            encrypted = System.Convert.ToBase64String(Encoding.ASCII.GetBytes(encrypted));
            string nonce = System.Convert.ToBase64String(Guid.NewGuid().ToByteArray()[..Constants.UserModel.KeyNonceByteCount]);

            object body_Create = new { Id = id, Kind = 1, Name = "  My Claude ", Provider = "Anthropic", Model = "claude-opus-5-5", Key = new { Encrypted = encrypted, Nonce = nonce, Version = 1, Hint = "x7Qa" } };
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "user/models", body_Create));
            Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(HttpMethod.Post, "user/models", CloudBody("MY CLAUDE")));

            string json_List = await httpClient.GetStringAsync("user/models");
            Assert.DoesNotContain(encrypted, json_List, StringComparison.Ordinal);
            Assert.DoesNotContain(nonce, json_List, StringComparison.Ordinal);
            UserModel userModel = Parse(json_List);
            Assert.Equal(id, userModel.Id);
            Assert.Equal("My Claude", userModel.Name);
            Assert.Equal("x7Qa", userModel.KeyHint);
            Assert.False(userModel.IsDefault);

            using (HttpResponseMessage httpResponseMessage_Secret = await httpClient.GetAsync($"user/models/{id}/secret"))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Secret.StatusCode);
                Assert.True(httpResponseMessage_Secret.Headers.CacheControl?.NoStore);
                UserModelKey userModelKey = new(JsonNode.Parse(await httpResponseMessage_Secret.Content.ReadAsStringAsync()) as JsonObject);
                Assert.Equal(encrypted, userModelKey.Encrypted);
                Assert.Equal(nonce, userModelKey.Nonce);
                Assert.Equal(1, userModelKey.Version);
            }

            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, $"user/models/{id}/status", new { TestResult = (int)UserModelTestResult.Works }));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, $"user/models/{id}/default", new { }));
            userModel = Parse(await httpClient.GetStringAsync("user/models"));
            Assert.True(userModel.IsDefault);
            Assert.Equal(UserModelTestResult.Works, userModel.TestResult);
            Assert.NotNull(userModel.TestedAt);
            Assert.NotNull(userModel.LastUsedAt);

            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, $"user/models/{id}/default?isdefault=false", new { }));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, $"user/models/{id}/update", new { Name = "Renamed", Model = "claude-haiku-5-5", Key = new { Encrypted = encrypted, Nonce = nonce, Version = 2, Hint = "new1" } }));
            userModel = Parse(await httpClient.GetStringAsync("user/models"));
            Assert.False(userModel.IsDefault);
            Assert.Equal("Renamed", userModel.Name);
            Assert.Equal("claude-haiku-5-5", userModel.Model);
            Assert.Equal("new1", userModel.KeyHint);

            // Another signed-in account.
            SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.userwebapi.other@example.com", DateTimeOffset.UtcNow)!);
            Assert.Equal("[]", await httpClient.GetStringAsync("user/models"));
            await AssertNotFoundAsync();

            SetBearer(httpClient, tokenString!);
            Assert.Equal("Renamed", Parse(await httpClient.GetStringAsync("user/models")).Name);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Delete, $"user/models?id={id}", null));
            await AssertNotFoundAsync();

            async Task AssertNotFoundAsync()
            {
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Post, $"user/models/{id}/update", new { Name = "Mine", Model = "m" }));
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Post, $"user/models/{id}/default", new { }));
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Post, $"user/models/{id}/status", new { TestResult = 1 }));
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Get, $"user/models/{id}/secret", null));
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Delete, $"user/models?id={id}", null));
            }

            async Task<AssistantAccess> AssistantAccessAsync()
            {
                return (AssistantAccess)JsonNode.Parse(await httpClient.GetStringAsync("user/assistantaccess"))!["AssistantAccess"]!.GetValue<int>();
            }

            async Task<HttpStatusCode> StatusAsync(HttpMethod httpMethod, string path, object? body)
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, httpMethod, path, body);
                return httpResponseMessage.StatusCode;
            }

            static UserModel Parse(string json)
            {
                return new UserModel(Assert.Single(JsonNode.Parse(json)!.AsArray()) as JsonObject);
            }
        }

        /// <summary>
        /// Tests the status route of a connection after a real sign-in: a status carrying only the time of the last use changes nothing but that time; one carrying only a test result stores it and the time it was made; one carrying a newer key replaces the key and its hint while the test result survives; a key whose version is not higher than the stored one is refused with 409 and changes nothing; an empty body changes nothing; and another account gets 404.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_Models_Status()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();
            HttpClient httpClient = userWebAPIHost.HttpClient;

            string? tokenString = await LoginAsync(httpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(httpClient, tokenString!);

            Guid id = Guid.NewGuid();
            object body_Create = new { Id = id, Kind = 1, Name = "Status Claude", Provider = "Anthropic", Model = "claude-opus-5-5", Key = new { Encrypted = System.Convert.ToBase64String(new byte[40]), Nonce = System.Convert.ToBase64String(new byte[12]), Version = 1, Hint = "x7Qa" } };
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "user/models", body_Create));

            UserModel userModel = Parse(await httpClient.GetStringAsync("user/models"));
            Assert.Equal(id, userModel.Id);

            DateTimeOffset used = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, $"user/models/{id}/status", new { Used = used }));
            userModel = Parse(await httpClient.GetStringAsync("user/models"));
            Assert.Equal(used, userModel.LastUsedAt);
            Assert.Equal(UserModelTestResult.Undefined, userModel.TestResult);
            Assert.Null(userModel.TestedAt);

            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, $"user/models/{id}/status", new { TestResult = (int)UserModelTestResult.Works }));
            userModel = Parse(await httpClient.GetStringAsync("user/models"));
            Assert.Equal(UserModelTestResult.Works, userModel.TestResult);
            Assert.NotNull(userModel.TestedAt);
            Assert.Equal(used, userModel.LastUsedAt);

            string encrypted = System.Convert.ToBase64String([.. Guid.NewGuid().ToByteArray(), .. Guid.NewGuid().ToByteArray()]);
            string nonce = System.Convert.ToBase64String(Guid.NewGuid().ToByteArray()[..Constants.UserModel.KeyNonceByteCount]);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, $"user/models/{id}/status", new { Key = new { Encrypted = encrypted, Nonce = nonce, Version = 2, Hint = "new1" } }));
            userModel = Parse(await httpClient.GetStringAsync("user/models"));
            Assert.Equal("new1", userModel.KeyHint);
            Assert.Equal(UserModelTestResult.Works, userModel.TestResult);
            Assert.NotNull(userModel.TestedAt);

            using (HttpResponseMessage httpResponseMessage_Secret = await httpClient.GetAsync($"user/models/{id}/secret"))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Secret.StatusCode);
                UserModelKey userModelKey = new(JsonNode.Parse(await httpResponseMessage_Secret.Content.ReadAsStringAsync()) as JsonObject);
                Assert.Equal(encrypted, userModelKey.Encrypted);
                Assert.Equal(2, userModelKey.Version);
            }

            await AssertKeyVersionRefusedAsync(id, encrypted, nonce, 2);
            await AssertKeyVersionRefusedAsync(id, encrypted, nonce, 1);

            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, $"user/models/{id}/status", new { }));
            userModel = Parse(await httpClient.GetStringAsync("user/models"));
            Assert.Equal("new1", userModel.KeyHint);
            Assert.Equal(UserModelTestResult.Works, userModel.TestResult);

            SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.models.status.other@example.com", DateTimeOffset.UtcNow)!);
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Post, $"user/models/{id}/status", new { TestResult = (int)UserModelTestResult.Works }));

            async Task AssertKeyVersionRefusedAsync(Guid id_Connection, string encrypted_Key, string nonce_Key, int version)
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, HttpMethod.Post, $"user/models/{id_Connection}/status", new { Key = new { Encrypted = encrypted_Key, Nonce = nonce_Key, Version = version, Hint = "new1" } });
                Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage.StatusCode);
                Assert.Contains("KeyVersionNotHigher", await httpResponseMessage.Content.ReadAsStringAsync(), StringComparison.Ordinal);

                UserModel userModel = Parse(await httpClient.GetStringAsync("user/models"));
                Assert.Equal("new1", userModel.KeyHint);
                Assert.Equal(UserModelTestResult.Works, userModel.TestResult);
            }

            async Task<HttpStatusCode> StatusAsync(HttpMethod httpMethod, string path, object? body)
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, httpMethod, path, body);
                return httpResponseMessage.StatusCode;
            }

            static UserModel Parse(string json)
            {
                return new UserModel(Assert.Single(JsonNode.Parse(json)!.AsArray()) as JsonObject);
            }
        }

        /// <summary>
        /// Tests the limit on the number of connections an account may hold: ten added one by one all answer 200, an eleventh is refused with 409 <c>LimitReached</c>, and after the account's <c>assistant.maxOwnModels</c> setting is raised the eleventh is accepted.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_Models_Limit()
        {
            await using UserWebAPITestUser? userWebAPITestUser = await UserWebAPITestUser.CreateAsync();
            if (userWebAPITestUser is null)
            {
                return;
            }

            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();
            HttpClient httpClient = userWebAPIHost.HttpClient;

            string? tokenString = await LoginAsync(httpClient);
            Assert.False(string.IsNullOrWhiteSpace(tokenString));
            SetBearer(httpClient, tokenString!);

            for (int index = 1; index <= 10; index++)
            {
                Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "user/models", CloudBody($"Model {index}")));
            }

            using (HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, HttpMethod.Post, "user/models", CloudBody("Model 11")))
            {
                Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage.StatusCode);
                Assert.Contains("LimitReached", await httpResponseMessage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.Equal(AssistantSettingChange.Done, await userWebAPITestUser.UserPostgreSQLConverter.SetAssistantSettingAsync(Constants.AssistantSetting.MaxOwnModels, AssistantSettingSource.Account, UserWebAPITestUser.Email, 15, "xunit"));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "user/models", CloudBody("Model 11")));

            async Task<HttpStatusCode> StatusAsync(HttpMethod httpMethod, string path, object? body)
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, httpMethod, path, body);
                return httpResponseMessage.StatusCode;
            }
        }

        /// <summary>
        /// Builds a valid body for a new cloud connection with the given name.
        /// </summary>
        private static object CloudBody(string name)
        {
            return new
            {
                Id = Guid.NewGuid(),
                Kind = 1,
                Name = name,
                Provider = "Anthropic",
                Model = "claude-opus-5-5",
                Key = new { Encrypted = System.Convert.ToBase64String(new byte[40]), Nonce = System.Convert.ToBase64String(new byte[12]), Version = 1, Hint = "x7Qa" }
            };
        }

        /// <summary>
        /// Sends a request with an optional JSON body.
        /// </summary>
        private static async Task<HttpResponseMessage> SendModelAsync(HttpClient httpClient, HttpMethod httpMethod, string path, object? body)
        {
            using HttpRequestMessage httpRequestMessage = new(httpMethod, path);
            if (body is not null)
            {
                httpRequestMessage.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            }

            return await httpClient.SendAsync(httpRequestMessage);
        }
    }
}
