using DiGi.Harness.Classes;
using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        private const string Email_Model = "anna@example.test";

        private const string Key_Model = "sk-test-0123456789-abcdef-x7Qa";

        private const string Id_Model = "6f9619ff-8b86-d011-b42d-00c04fc964ff";

        private const string Json_Models = """[{"Id":"6f9619ff-8b86-d011-b42d-00c04fc964ff","Kind":1,"Name":"Mine","Provider":"mistral","Model":"mistral-large","KeyHint":"abcd"},{"Id":"11111111-1111-1111-1111-111111111111","Kind":2,"Name":"Home","Provider":null,"Model":"qwen"}]""";

        private static readonly string Secret_Model = System.Convert.ToBase64String([.. Enumerable.Repeat((byte)7, 32)]);

        /// <summary>
        /// Tests <see cref="Query.TryGetModelKey(string?, out string?)"/>: the blanks around a key are cut; a control character, a key shorter than nine characters or longer than 2,032 UTF-8 bytes is refused.
        /// </summary>
        [Fact]
        public void Query_TryGetModelKey()
        {
            Assert.True("  sk-123456789 \r\n".TryGetModelKey(out string? key));
            Assert.Equal("sk-123456789", key);
            Assert.True("123456789".TryGetModelKey(out key));
            Assert.True(new string('a', 2032).TryGetModelKey(out key));

            foreach (string? value in new[] { null, "", "         ", "12345678", "  12345678  ", "sk-1234\n56789", "sk-1234\t56789", new string('a', 2033), new string('ż', 1017) })
            {
                Assert.False(value.TryGetModelKey(out key), value);
                Assert.Null(key);
            }
        }

        /// <summary>
        /// Tests <see cref="Query.TryGetUserModelProvider(string?, Guid, out string?)"/> on the answer of <c>GET user/models</c>.
        /// </summary>
        [Fact]
        public void Query_TryGetUserModelProvider()
        {
            Assert.True(Json_Models.TryGetUserModelProvider(Guid.Parse(Id_Model), out string? provider));
            Assert.Equal("mistral", provider);

            Assert.True(Json_Models.TryGetUserModelProvider(Guid.Parse("11111111-1111-1111-1111-111111111111"), out provider));
            Assert.Null(provider);

            foreach (string? json in new[] { Json_Models, null, "", "{}", "not json", "[null,1,\"a\"]", "[{\"Id\":5}]" })
            {
                Assert.False(json.TryGetUserModelProvider(Guid.Parse("22222222-2222-2222-2222-222222222222"), out provider), json);
                Assert.Null(provider);
            }
        }

        /// <summary>
        /// Tests the model relays of <see cref="UserController"/> that carry no key: nothing is asked without a cookie (401) or an identifier (400); the list, the default and the removal reach their method and address with the cookie token as <c>Bearer</c>; a success is relayed as JSON, a refusal without its body, an unreachable service as 503.
        /// </summary>
        [Fact]
        public async Task UserController_Models_Relay()
        {
            UserServiceStub userServiceStub = UserServiceStub_Models();
            Guid id = Guid.Parse(Id_Model);

            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).GetModelsAsync()));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).CreateModelAsync(UserModelCreateParameter_Cloud())));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).UpdateModelAsync(new UserModelUpdateParameter() { Id = id, Name = "Mine", Model = "m" })));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).SetModelDefaultAsync(new UserModelDefaultParameter() { Id = id })));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).RemoveModelAsync(new UserModelRemoveParameter() { Id = id })));

            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateModelAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).UpdateModelAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).UpdateModelAsync(new UserModelUpdateParameter() { Id = Guid.Empty })));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetModelDefaultAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetModelDefaultAsync(new UserModelDefaultParameter())));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).RemoveModelAsync(new UserModelRemoveParameter() { Id = Guid.Empty })));
            Assert.Empty(userServiceStub.Requests);

            ContentResult contentResult = Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).GetModelsAsync());
            Assert.Equal(Json_Models, contentResult.Content);
            Assert.Equal(HttpMethod.Get, userServiceStub.Requests[^1].Method);
            Assert.Equal(Constants.Default.UserModelsUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);

            Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetModelDefaultAsync(new UserModelDefaultParameter() { Id = id }));
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[^1].Method);
            Assert.Equal($"{Constants.Default.UserModelsUri}/{Id_Model}/default?isdefault=true", userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("{}", userServiceStub.Requests[^1].Body);

            Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetModelDefaultAsync(new UserModelDefaultParameter() { Id = id, IsDefault = false }));
            Assert.Equal($"{Constants.Default.UserModelsUri}/{Id_Model}/default?isdefault=false", userServiceStub.Requests[^1].RequestUri?.ToString());

            Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).RemoveModelAsync(new UserModelRemoveParameter() { Id = id }));
            Assert.Equal(HttpMethod.Delete, userServiceStub.Requests[^1].Method);
            Assert.Equal($"{Constants.Default.UserModelsUri}?id={Id_Model}", userServiceStub.Requests[^1].RequestUri?.ToString());

            UserServiceStub userServiceStub_Refusing = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.Forbidden, """{"Reason":"SessionNotFresh"}"""));
            StatusCodeResult statusCodeResult = Assert.IsType<StatusCodeResult>(await UserController_Stub(userServiceStub_Refusing, HttpContext_User("old-token")).RemoveModelAsync(new UserModelRemoveParameter() { Id = id }));
            Assert.Equal(StatusCodes.Status403Forbidden, statusCodeResult.StatusCode);

            UserServiceStub userServiceStub_Down = new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made"));
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub_Down, HttpContext_User("good-token")).GetModelsAsync()));
        }

        /// <summary>
        /// Tests adding a model: a cloud key leaves this host only sealed to the account, the new identifier and the trimmed service, with its last four characters; the body has exactly the service's property names; neither an answer nor a log line holds the key; a model on the visitor's computer passes its machine and no key.
        /// </summary>
        [Fact]
        public async Task UserController_Models_Create()
        {
            await WithModelKeys(Json_ModelKeys_Test(), async path =>
            {
                UserServiceStub userServiceStub = UserServiceStub_Models();

                UserModelCreateParameter userModelCreateParameter = UserModelCreateParameter_Cloud();
                userModelCreateParameter.Provider = " mistral ";
                userModelCreateParameter.Key = "  " + Key_Model + "\r\n";

                ContentResult contentResult = Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateModelAsync(userModelCreateParameter));
                Assert.DoesNotContain(Key_Model, contentResult.Content);

                Assert.Equal([Constants.Default.UserSessionUri, Constants.Default.UserModelsUri], userServiceStub.Requests.Select(x => x.RequestUri?.ToString()));
                Assert.Equal(HttpMethod.Post, userServiceStub.Requests[^1].Method);
                Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);

                string body = userServiceStub.Requests[^1].Body!;
                Assert.DoesNotContain(Key_Model, body);

                JsonObject jsonObject = JsonNode.Parse(body)!.AsObject();
                Assert.Equal(["Id", "Kind", "Name", "Provider", "Model", "Key", "NodeId"], jsonObject.Select(x => x.Key));

                JsonObject jsonObject_Key = jsonObject["Key"]!.AsObject();
                Assert.Equal(["Encrypted", "Nonce", "Version", "Hint"], jsonObject_Key.Select(x => x.Key));

                Guid id = jsonObject["Id"]!.GetValue<Guid>();
                Assert.NotEqual(Guid.Empty, id);
                Assert.Equal(1, jsonObject["Kind"]!.GetValue<int>());
                Assert.Equal("Mine", jsonObject["Name"]!.GetValue<string>());
                Assert.Equal("mistral", jsonObject["Provider"]!.GetValue<string>());
                Assert.Equal("mistral-large", jsonObject["Model"]!.GetValue<string>());
                Assert.Null(jsonObject["NodeId"]);
                Assert.Equal("x7Qa", jsonObject_Key["Hint"]!.GetValue<string>());
                Assert.Equal(1, jsonObject_Key["Version"]!.GetValue<int>());
                Assert.Equal(Key_Model, Opened(path, jsonObject_Key, id, "mistral"));

                Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateModelAsync(UserModelCreateParameter_Cloud()));
                JsonObject jsonObject_Second = JsonNode.Parse(userServiceStub.Requests[^1].Body!)!.AsObject();
                Assert.NotEqual(id, jsonObject_Second["Id"]!.GetValue<Guid>());
                Assert.NotEqual(jsonObject_Key["Nonce"]!.GetValue<string>(), jsonObject_Second["Key"]!["Nonce"]!.GetValue<string>());

                Guid nodeId = Guid.Parse("33333333-3333-3333-3333-333333333333");
                int count = userServiceStub.Requests.Count;
                Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateModelAsync(new UserModelCreateParameter() { Kind = 2, Name = "Home", Model = "qwen", NodeId = nodeId }));
                Assert.Equal(count + 1, userServiceStub.Requests.Count);
                JsonObject jsonObject_Own = JsonNode.Parse(userServiceStub.Requests[^1].Body!)!.AsObject();
                Assert.Equal(2, jsonObject_Own["Kind"]!.GetValue<int>());
                Assert.Equal(nodeId, jsonObject_Own["NodeId"]!.GetValue<Guid>());
                Assert.Null(jsonObject_Own["Key"]);
                Assert.Null(jsonObject_Own["Provider"]);

                string log = Text_Log();
                Assert.Contains("ModelKeySecrets:", log);
                Assert.DoesNotContain(Key_Model, log);
                Assert.DoesNotContain(Secret_Model, log);
            });
        }

        /// <summary>
        /// Tests what stops an add before the service is asked to store anything: a key or a service that cannot be sealed, an unknown kind, a key for the visitor's own computer, a session that names no account, and a web server without <c>ModelKeys.json</c> (503).
        /// </summary>
        [Fact]
        public async Task UserController_Models_Create_Refused()
        {
            await WithModelKeys(Json_ModelKeys_Test(), async path =>
            {
                UserServiceStub userServiceStub = UserServiceStub_Models();

                List<Action<UserModelCreateParameter>> changes =
                [
                    x => x.Key = null,
                    x => x.Key = "12345678",
                    x => x.Key = "sk-1234\n56789",
                    x => x.Key = new string('a', 2033),
                    x => x.Provider = null,
                    x => x.Provider = "  ",
                    x => x.Provider = "a\nb",
                    x => x.Provider = new string('a', 61),
                    x => x.Kind = 0,
                    x => x.Kind = 3,
                    x => x.Kind = 2,
                ];

                foreach (Action<UserModelCreateParameter> change in changes)
                {
                    UserModelCreateParameter userModelCreateParameter = UserModelCreateParameter_Cloud();
                    change(userModelCreateParameter);
                    Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateModelAsync(userModelCreateParameter)));
                }

                Assert.Empty(userServiceStub.Requests);

                Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("expired-token")).CreateModelAsync(UserModelCreateParameter_Cloud())));
                Assert.DoesNotContain(userServiceStub.Requests, x => x.Method == HttpMethod.Post);

                // A session that cannot be looked up is not an expired one: a 401 would sign the visitor out.
                Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("down-token")).CreateModelAsync(UserModelCreateParameter_Cloud())));
                Assert.DoesNotContain(userServiceStub.Requests, x => x.Method == HttpMethod.Post);

                IActionResult actionResult_Full = await UserController_Stub(userServiceStub, HttpContext_User("full-token")).CreateModelAsync(UserModelCreateParameter_Cloud());
                Assert.Equal(StatusCodes.Status409Conflict, Assert.IsType<StatusCodeResult>(actionResult_Full).StatusCode);

                Environment.SetEnvironmentVariable(DiGi.Harness.Constants.ModelKey.EnvironmentVariableName, path + ".missing");
                int count = userServiceStub.Requests.Count;
                Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateModelAsync(UserModelCreateParameter_Cloud())));
                Assert.DoesNotContain(userServiceStub.Requests.Skip(count), x => x.Method == HttpMethod.Post);
            });
        }

        /// <summary>
        /// Tests changing a model: without a key only the name and the model are sent; a new key is sealed to the service the stored connection names, whatever the browser says; an unknown connection is 404 and a model on the visitor's computer takes no key.
        /// </summary>
        [Fact]
        public async Task UserController_Models_Update()
        {
            await WithModelKeys(Json_ModelKeys_Test(), async path =>
            {
                UserServiceStub userServiceStub = UserServiceStub_Models();
                Guid id = Guid.Parse(Id_Model);
                string requestUri = $"{Constants.Default.UserModelsUri}/{Id_Model}/update";

                Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).UpdateModelAsync(new UserModelUpdateParameter() { Id = id, Name = "Renamed", Model = "mistral-small" }));
                Assert.Equal(requestUri, Assert.Single(userServiceStub.Requests).RequestUri?.ToString());
                JsonObject jsonObject = JsonNode.Parse(userServiceStub.Requests[^1].Body!)!.AsObject();
                Assert.Equal("Renamed", jsonObject["Name"]!.GetValue<string>());
                Assert.Equal("mistral-small", jsonObject["Model"]!.GetValue<string>());
                Assert.Null(jsonObject["Key"]);

                userServiceStub.Requests.Clear();
                Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).UpdateModelAsync(new UserModelUpdateParameter() { Id = id, Name = "Mine", Model = "mistral-large", Key = Key_Model }));
                Assert.Equal([Constants.Default.UserModelsUri, Constants.Default.UserSessionUri, requestUri], userServiceStub.Requests.Select(x => x.RequestUri?.ToString()));
                Assert.DoesNotContain(Key_Model, userServiceStub.Requests[^1].Body!);
                JsonObject jsonObject_Key = JsonNode.Parse(userServiceStub.Requests[^1].Body!)!["Key"]!.AsObject();
                Assert.Equal("x7Qa", jsonObject_Key["Hint"]!.GetValue<string>());
                Assert.Equal(Key_Model, Opened(path, jsonObject_Key, id, "mistral"));

                userServiceStub.Requests.Clear();
                Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).UpdateModelAsync(new UserModelUpdateParameter() { Id = id, Name = "Mine", Model = "m", Key = "short" })));
                Assert.Empty(userServiceStub.Requests);

                Assert.Equal(StatusCodes.Status404NotFound, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).UpdateModelAsync(new UserModelUpdateParameter() { Id = Guid.Parse("22222222-2222-2222-2222-222222222222"), Name = "n", Model = "m", Key = Key_Model })));
                Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).UpdateModelAsync(new UserModelUpdateParameter() { Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Name = "n", Model = "m", Key = Key_Model })));
                Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("unknown-token")).UpdateModelAsync(new UserModelUpdateParameter() { Id = id, Name = "n", Model = "m", Key = Key_Model })));
                Assert.DoesNotContain(userServiceStub.Requests, x => x.Method == HttpMethod.Post);

                Environment.SetEnvironmentVariable(DiGi.Harness.Constants.ModelKey.EnvironmentVariableName, path + ".missing");
                Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).UpdateModelAsync(new UserModelUpdateParameter() { Id = id, Name = "n", Model = "m", Key = Key_Model })));
                Assert.DoesNotContain(userServiceStub.Requests, x => x.Method == HttpMethod.Post);
            });
        }

        /// <summary>
        /// Tests the model and setting routes through the real MVC pipeline: the camelCase bodies a page posts are bound, no header of the browser reaches the service, and every write carries a request size limit.
        /// </summary>
        [Fact]
        public async Task UserController_Models_Pipeline()
        {
            await WithModelKeys(Json_ModelKeys_Test(), async path =>
            {
                UserServiceStub userServiceStub = UserServiceStub_Models();

                WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
                webApplicationBuilder.WebHost.UseTestServer();
                await Modify.InitializeAsync(webApplicationBuilder.Services);
                webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
                webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(UserController).Assembly);

                await using WebApplication webApplication = webApplicationBuilder.Build();
                webApplication.MapControllers();
                await webApplication.StartAsync();

                using HttpClient httpClient = webApplication.GetTestClient();

                async Task<string> PostAsync(string requestUri, string json)
                {
                    using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, requestUri) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                    httpRequestMessage.Headers.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token; other=1");
                    httpRequestMessage.Headers.Add("X-DiGi-Subject", "model");
                    httpRequestMessage.Headers.Add("X-DiGi-Client-IP", "203.0.113.9");
                    httpRequestMessage.Headers.Add("CF-Connecting-IP", "203.0.113.9");
                    httpRequestMessage.Headers.Add("Authorization", "Bearer browser-token");

                    using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);
                    string content = await httpResponseMessage.Content.ReadAsStringAsync();
                    Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.OK, $"POST {requestUri} answered {(int)httpResponseMessage.StatusCode}.");
                    Assert.DoesNotContain(Key_Model, content);

                    return userServiceStub.Requests[^1].Body ?? string.Empty;
                }

                string body = await PostAsync("user/models", "{\"kind\":1,\"name\":\"Mine\",\"provider\":\"mistral\",\"model\":\"mistral-large\",\"key\":\"" + Key_Model + "\"}");
                JsonObject jsonObject = JsonNode.Parse(body)!.AsObject();
                Assert.Equal("mistral-large", jsonObject["Model"]!.GetValue<string>());
                Assert.Equal(Key_Model, Opened(path, jsonObject["Key"]!.AsObject(), jsonObject["Id"]!.GetValue<Guid>(), "mistral"));

                body = await PostAsync("user/models/update", "{\"id\":\"" + Id_Model + "\",\"name\":\"Renamed\",\"model\":\"m\"}");
                Assert.Equal("Renamed", JsonNode.Parse(body)!["Name"]!.GetValue<string>());

                await PostAsync("user/models/default", "{\"id\":\"" + Id_Model + "\",\"isDefault\":false}");
                Assert.EndsWith($"/{Id_Model}/default?isdefault=false", userServiceStub.Requests[^1].RequestUri?.ToString());

                await PostAsync("user/models/remove", "{\"id\":\"" + Id_Model + "\"}");
                Assert.EndsWith($"?id={Id_Model}", userServiceStub.Requests[^1].RequestUri?.ToString());

                body = await PostAsync("user/assistant/settings", "{\"key\":\"assistant.dailyMessages\",\"value\":5}");
                Assert.Equal("""{"Key":"assistant.dailyMessages","Value":5}""", body);

                foreach (List<string> headers in userServiceStub.Headers)
                {
                    Assert.DoesNotContain(headers, x => x.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase));
                    Assert.DoesNotContain(headers, x => x.StartsWith("X-DiGi-", StringComparison.OrdinalIgnoreCase));
                    Assert.DoesNotContain(headers, x => x.StartsWith("CF-", StringComparison.OrdinalIgnoreCase));
                    Assert.DoesNotContain(headers, x => x.Contains("browser-token", StringComparison.Ordinal));
                }

                await webApplication.StopAsync();
            });

            List<MethodInfo> methodInfos =
            [
                .. typeof(UserController).GetMethods().Where(x => x.Name is nameof(UserController.CreateModelAsync) or nameof(UserController.UpdateModelAsync) or nameof(UserController.SetModelDefaultAsync) or nameof(UserController.RemoveModelAsync) or nameof(UserController.SetAssistantSettingAsync))
            ];

            Assert.Equal(5, methodInfos.Count);
            Assert.All(methodInfos, x => Assert.NotNull(x.GetCustomAttribute<RequestSizeLimitAttribute>()));
        }

        private static string Json_ModelKeys_Test()
        {
            return "{ \"Secrets\": [ { \"Version\": 1, \"Secret\": \"" + Secret_Model + "\" } ] }";
        }

        /// <summary>
        /// Runs a test with <c>DIGI_MODEL_KEYS_PATH</c> naming a file of the given content, and restores the variable.
        /// </summary>
        private static async Task WithModelKeys(string json, Func<string, Task> func)
        {
            string? directory = Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly());
            Assert.NotNull(directory);

            string path = Path.Combine(directory!, "ModelKeys_Relay.json");
            File.WriteAllText(path, json);

            string? value = Environment.GetEnvironmentVariable(DiGi.Harness.Constants.ModelKey.EnvironmentVariableName);
            try
            {
                Environment.SetEnvironmentVariable(DiGi.Harness.Constants.ModelKey.EnvironmentVariableName, path);
                await func(path);
            }
            finally
            {
                Environment.SetEnvironmentVariable(DiGi.Harness.Constants.ModelKey.EnvironmentVariableName, value);
            }
        }

        private static UserModelCreateParameter UserModelCreateParameter_Cloud()
        {
            return new UserModelCreateParameter() { Kind = 1, Name = "Mine", Provider = "mistral", Model = "mistral-large", Key = Key_Model };
        }

        /// <summary>
        /// A user service that knows the account of <c>good-token</c> and <c>full-token</c> (which may store no further model) and two connections, and that cannot look up the session of <c>down-token</c> (503).
        /// </summary>
        private static UserServiceStub UserServiceStub_Models()
        {
            return new UserServiceStub((httpRequestMessage, body) =>
            {
                string? token = httpRequestMessage.Headers.Authorization?.Parameter;
                if (token == "down-token")
                {
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                }

                if (token is not ("good-token" or "full-token"))
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                }

                string requestUri = httpRequestMessage.RequestUri!.ToString();
                if (requestUri == Constants.Default.UserSessionUri)
                {
                    return UserServiceJson(HttpStatusCode.OK, "{\"email\":\"" + Email_Model + "\"}");
                }

                if (httpRequestMessage.Method == HttpMethod.Get)
                {
                    return UserServiceJson(HttpStatusCode.OK, Json_Models);
                }

                return token == "full-token" ? UserServiceJson(HttpStatusCode.Conflict, """{"Reason":"LimitReached"}""") : UserServiceJson(HttpStatusCode.OK, """{"id":"stored"}""");
            });
        }

        /// <summary>
        /// Opens the sealed key of a relayed body with the test secret, as an assistant host would; null when it does not open.
        /// </summary>
        private static string? Opened(string path, JsonObject jsonObject_Key, Guid id, string provider)
        {
            ModelKeySecrets? modelKeySecrets = DiGi.Harness.Create.ModelKeySecrets(path);
            DiGi.Harness.Query.TryDecryptModelKey(modelKeySecrets, jsonObject_Key["Encrypted"]!.GetValue<string>(), jsonObject_Key["Nonce"]!.GetValue<string>(), jsonObject_Key["Version"]!.GetValue<int>(), Email_Model, id, provider, out string? key);

            return key;
        }

        /// <summary>
        /// The text of every log file DiGi.Serilog has written for this test run, read while its sink holds them open.
        /// </summary>
        private static string Text_Log()
        {
            string directory = Path.Combine(DiGi.Serilog.Settings.LoggerManager.Directory ?? AppContext.BaseDirectory, DiGi.Serilog.Constants.Name.Directory.Logs);

            StringBuilder stringBuilder = new();
            foreach (string path in Directory.Exists(directory) ? Directory.GetFiles(directory) : [])
            {
                using FileStream fileStream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using StreamReader streamReader = new(fileStream);
                stringBuilder.Append(streamReader.ReadToEnd());
            }

            return stringBuilder.ToString();
        }
    }
}
