using DiGi.User.Classes;
using DiGi.User.Enums;
using DiGi.User.WebAPI.Classes;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Asserts that every <c>POST</c> of the AI model and assistant routes carries a request size limit of
        /// <see cref="Constants.UserModel.RequestByteCount_Maximum"/> bytes - the largest encrypted key as Base64 fits
        /// within it with room to spare, and one over it is refused with 413 before the body is read.
        /// <para>Asserted on the attribute, not over the wire: the in-memory test server buffers request bodies and does not
        /// enforce <see cref="RequestSizeLimitAttribute"/>, so a larger body reaches the action here and only the deployed
        /// server answers 413.</para>
        /// </summary>
        [Fact]
        public void UserController_RequestSizeLimit()
        {
            string[] names =
            [
                nameof(UserController.CreateModelAsync),
                nameof(UserController.UpdateModelAsync),
                nameof(UserController.SetModelDefaultAsync),
                nameof(UserController.SetModelStatusAsync),
                nameof(UserController.SetAssistantSettingAsync),
                nameof(UserController.AddAssistantUsageAsync),
            ];

            foreach (string name in names)
            {
                MethodInfo methodInfo = typeof(UserController).GetMethod(name)!;
                IRequestSizeLimitMetadata requestSizeLimitMetadata = Assert.IsAssignableFrom<IRequestSizeLimitMetadata>(Assert.Single(methodInfo.GetCustomAttributes<RequestSizeLimitAttribute>()));
                Assert.Equal(Constants.UserModel.RequestByteCount_Maximum, requestSizeLimitMetadata.MaxRequestBodySize);
            }
        }

        /// <summary>
        /// Tests who may call the <c>user/assistant/settings</c> and <c>user/assistant/usage</c> routes and what they refuse before the database is reached; no case here needs one. Without a session and with a personal access token every route answers 401. With the header of an AI model every route answers 403 <c>NotForModels</c>, also from a fresh session. Only the settings route is closed to a session that is not fresh - it answers 403 <c>SessionNotFresh</c>, while the other two routes are not refused for freshness. A body that is not JSON answers 415, an empty one 400 and a negative count 400. The settings route keeps <c>assistant.ownMessagesPerDay</c> only: a Superuser key, an unknown key and a body without a key all answer 403 <c>NotForUser</c>.
        /// </summary>
        [Fact]
        public async Task UserController_Assistant_Refusals()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(new UserWebAPISessionsValidFromProvider());
            HttpClient httpClient = userWebAPIHost.HttpClient;

            (HttpMethod HttpMethod, string Path, object? Body)[] requests =
            [
                (HttpMethod.Get, "user/assistant/settings", null),
                (HttpMethod.Post, "user/assistant/settings", new { Key = Constants.AssistantSetting.OwnMessagesPerDay, Value = 10 }),
                (HttpMethod.Post, "user/assistant/usage", new { OwnModel = false, Messages = 1, Tokens = 1 }),
            ];

            foreach ((HttpMethod httpMethod, string path, object? body) in requests)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await SendModelAsync(httpClient, httpMethod, path, body)).StatusCode);
            }

            SetBearer(httpClient, Create.UserAccessTokenString());
            foreach ((HttpMethod httpMethod, string path, object? body) in requests)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await SendModelAsync(httpClient, httpMethod, path, body)).StatusCode);
            }

            SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.assistant.refusals@example.com", DateTimeOffset.UtcNow)!);
            httpClient.DefaultRequestHeaders.Add(Constants.Session.SubjectHeaderName, "Assistant");
            foreach ((HttpMethod httpMethod, string path, object? body) in requests)
            {
                await AssertForbiddenAsync(await SendModelAsync(httpClient, httpMethod, path, body), "NotForModels");
            }
            httpClient.DefaultRequestHeaders.Remove(Constants.Session.SubjectHeaderName);

            SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.assistant.refusals@example.com", DateTimeOffset.UtcNow.AddMinutes(-DiGi.WebAPI.Constants.Session.FreshMinutes - 1))!);
            await AssertForbiddenAsync(await SendModelAsync(httpClient, HttpMethod.Post, "user/assistant/settings", new { Key = Constants.AssistantSetting.OwnMessagesPerDay, Value = 10 }), "SessionNotFresh");
            (HttpMethod HttpMethod, string Path, object? Body)[] requests_NotFresh =
            [
                (HttpMethod.Get, "user/assistant/settings", null),
                (HttpMethod.Post, "user/assistant/usage", new { OwnModel = false, Messages = 1, Tokens = 1 }),
            ];
            foreach ((HttpMethod httpMethod, string path, object? body) in requests_NotFresh)
            {
                Assert.NotEqual(HttpStatusCode.Forbidden, (await SendModelAsync(httpClient, httpMethod, path, body)).StatusCode);
            }

            SetBearer(httpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.assistant.refusals@example.com", DateTimeOffset.UtcNow)!);
            string[] paths = ["user/assistant/settings", "user/assistant/usage"];
            foreach (string path in paths)
            {
                using HttpResponseMessage httpResponseMessage_Text = await httpClient.PostAsync(path, new StringContent("hello", Encoding.UTF8, "text/plain"));
                Assert.Equal(HttpStatusCode.UnsupportedMediaType, httpResponseMessage_Text.StatusCode);
            }

            using (HttpResponseMessage httpResponseMessage_Empty = await httpClient.PostAsync("user/assistant/usage", new StringContent(string.Empty, Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_Empty.StatusCode);
            }

            Assert.Equal(HttpStatusCode.BadRequest, (await SendModelAsync(httpClient, HttpMethod.Post, "user/assistant/usage", new { OwnModel = false, Messages = -1, Tokens = 1 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await SendModelAsync(httpClient, HttpMethod.Post, "user/assistant/usage", new { OwnModel = false, Messages = 1, Tokens = -1 })).StatusCode);

            foreach (object body in new object[] { new { Key = "assistant.messagesPerDay", Value = 10 }, new { Key = "assistant.unknown", Value = 10 }, new { Value = 10 } })
            {
                await AssertForbiddenAsync(await SendModelAsync(httpClient, HttpMethod.Post, "user/assistant/settings", body), "NotForUser");
            }

            static async Task AssertForbiddenAsync(HttpResponseMessage httpResponseMessage, string reason)
            {
                Assert.Equal(HttpStatusCode.Forbidden, httpResponseMessage.StatusCode);
                Assert.Contains($"\"{reason}\"", await httpResponseMessage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Tests the life of the assistant limits through the HTTP routes after a real sign-in: the settings route lists the five limits with their defaults, ranges and the use of both kinds of model; the one limit the user owns starts without an own value and follows the stricter of the two; a value looser than the allowed one and one outside the range are refused with 400, each naming the range; a reset takes the own value away again. No answer of these routes shows a password or any key material.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_Assistant_Settings_RoundTrip()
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

            JsonObject jsonObject = await SettingsAsync();
            JsonArray settings = Assert.IsType<JsonArray>(jsonObject["Settings"]);
            Assert.Equal(5, settings.Count);
            JsonArray usage = Assert.IsType<JsonArray>(jsonObject["Usage"]);
            Assert.Equal(2, usage.Count);
            foreach (JsonNode? jsonNode in usage)
            {
                JsonObject jsonObject_Usage = Assert.IsType<JsonObject>(jsonNode);
                Assert.Equal(0, jsonObject_Usage["Messages"]?.GetValue<int>());
                Assert.Equal(0, jsonObject_Usage["Tokens"]?.GetValue<int>());
            }

            JsonObject ownSetting = AssertOwnSetting(settings);
            Assert.Equal(200, ownSetting["DefaultValue"]?.GetValue<int>());
            Assert.Equal(0, ownSetting["Minimum"]?.GetValue<int>());
            Assert.Equal(5000, ownSetting["Maximum"]?.GetValue<int>());
            Assert.Null(ownSetting["OwnValue"]);

            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "user/assistant/settings", new { Key = Constants.AssistantSetting.OwnMessagesPerDay, Value = 50 }));
            ownSetting = AssertOwnSetting((await SettingsAsync())["Settings"] as JsonArray);
            Assert.Equal(50, ownSetting["OwnValue"]?.GetValue<int>());
            Assert.Equal(50, ownSetting["Value"]?.GetValue<int>());
            Assert.Equal(3, ownSetting["Source"]?.GetValue<int>());

            await AssertBadRequestAsync(300, "200");
            await AssertBadRequestAsync(6000, "5000");

            Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "user/assistant/settings", new { Key = Constants.AssistantSetting.OwnMessagesPerDay }));
            ownSetting = AssertOwnSetting((await SettingsAsync())["Settings"] as JsonArray);
            Assert.Null(ownSetting["OwnValue"]);
            Assert.Equal(200, ownSetting["Value"]?.GetValue<int>());

            async Task<JsonObject> SettingsAsync()
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, HttpMethod.Get, "user/assistant/settings", null);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                string json = await httpResponseMessage.Content.ReadAsStringAsync();
                AssertNoSecrets(json);
                return Assert.IsType<JsonObject>(JsonNode.Parse(json));
            }

            async Task<HttpStatusCode> StatusAsync(HttpMethod httpMethod, string path, object? body)
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, httpMethod, path, body);
                return httpResponseMessage.StatusCode;
            }

            async Task AssertBadRequestAsync(long value, string range)
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, HttpMethod.Post, "user/assistant/settings", new { Key = Constants.AssistantSetting.OwnMessagesPerDay, Value = value });
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage.StatusCode);
                Assert.Contains(range, await httpResponseMessage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            static JsonObject AssertOwnSetting(JsonArray? settings)
            {
                Assert.NotNull(settings);
                return Assert.Single(settings.OfType<JsonObject>(), setting => setting["Key"]?.GetValue<string>() == Constants.AssistantSetting.OwnMessagesPerDay);
            }

            static void AssertNoSecrets(string json)
            {
                Assert.DoesNotContain(UserWebAPITestUser.Password, json, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Tests today's use of the assistant through the HTTP routes after a real sign-in: a post answers with the totals of the day of the kind it counted, two posts at the same time are both counted, and the two kinds of model keep their own counters.
        /// <para>Requires a database: returns without asserting when User_PostgreSQL_Main.conf is absent or unreachable.</para>
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumFact]
        public async Task UserController_Assistant_Usage_RoundTrip()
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

            AssertUsage(await UsageAsync(new { OwnModel = false, Messages = 2, Tokens = 100 }), false, 2, 100);

            HttpResponseMessage[] httpResponseMessages = await Task.WhenAll(SendModelAsync(httpClient, HttpMethod.Post, "user/assistant/usage", new { OwnModel = false, Messages = 1, Tokens = 1 }), SendModelAsync(httpClient, HttpMethod.Post, "user/assistant/usage", new { OwnModel = false, Messages = 1, Tokens = 1 }));
            foreach (HttpResponseMessage httpResponseMessage in httpResponseMessages)
            {
                using (httpResponseMessage)
                {
                    Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                }
            }

            JsonArray usage_Digi = Assert.IsType<JsonArray>((await SettingsAsync())["Usage"]);
            JsonObject jsonObject_Digi = Assert.IsType<JsonObject>(Assert.Single(usage_Digi.OfType<JsonObject>(), usage => usage["OwnModel"]?.GetValue<bool>() == false));
            Assert.Equal(4, jsonObject_Digi["Messages"]?.GetValue<int>());
            Assert.Equal(102, jsonObject_Digi["Tokens"]?.GetValue<int>());

            AssertUsage(await UsageAsync(new { OwnModel = true, Messages = 5, Tokens = 50 }), true, 5, 50);

            async Task<JsonObject> UsageAsync(object body)
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, HttpMethod.Post, "user/assistant/usage", body);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                string json = await httpResponseMessage.Content.ReadAsStringAsync();
                AssertNoSecrets(json);
                return Assert.IsType<JsonObject>(JsonNode.Parse(json));
            }

            async Task<JsonObject> SettingsAsync()
            {
                using HttpResponseMessage httpResponseMessage = await SendModelAsync(httpClient, HttpMethod.Get, "user/assistant/settings", null);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                string json = await httpResponseMessage.Content.ReadAsStringAsync();
                AssertNoSecrets(json);
                return Assert.IsType<JsonObject>(JsonNode.Parse(json));
            }

            static void AssertUsage(JsonObject jsonObject, bool ownModel, int messages, int tokens)
            {
                Assert.Equal(ownModel, jsonObject["OwnModel"]?.GetValue<bool>() == true);
                Assert.Equal(messages, jsonObject["Messages"]?.GetValue<int>());
                Assert.Equal(tokens, jsonObject["Tokens"]?.GetValue<int>());
            }

            static void AssertNoSecrets(string json)
            {
                Assert.DoesNotContain(UserWebAPITestUser.Password, json, StringComparison.Ordinal);
            }
        }
    }
}