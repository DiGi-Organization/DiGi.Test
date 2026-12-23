using DiGi.Harness.WebAPI.Classes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using System.Net;
using System.Text.Json.Nodes;

namespace DiGi.Harness.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the services route: a signed-in user gets the one https service with its name, display name and key uri, the assistant's subject header is refused with 403 and NotForModels, nobody is answered with 401, a disabled harness with 503 and a host that serves no own models with 404.
        /// </summary>
        [Fact]
        public async Task OwnModelRoutes_Services()
        {
            using OwnModelFixture ownModelFixture = new();

            HarnessChatController harnessChatController = ownModelFixture.Controller("{}");
            IActionResult actionResult = await harnessChatController.ServicesAsync();
            Assert.Equal(200, OwnModelRoutes_Status(actionResult));
            ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
            JsonArray jsonArray = Assert.IsType<JsonArray>(JsonNode.Parse(contentResult.Content!));
            Assert.Single(jsonArray);
            JsonObject jsonObject = Assert.IsType<JsonObject>(jsonArray[0]);
            Assert.Equal("service", jsonObject["Name"]?.GetValue<string>());
            Assert.Equal("Service", jsonObject["DisplayName"]?.GetValue<string>());
            Assert.Equal("https://service.test/keys", jsonObject["KeyUri"]?.GetValue<string>());

            harnessChatController.Request.Headers["X-DiGi-Subject"] = "Assistant";
            actionResult = await harnessChatController.ServicesAsync();
            Assert.Equal(403, OwnModelRoutes_Status(actionResult));
            Assert.Contains("NotForModels", Assert.IsType<ContentResult>(actionResult).Content);

            ownModelFixture.HarnessUser = null;
            actionResult = await ownModelFixture.Controller("{}").ServicesAsync();
            Assert.Equal(401, OwnModelRoutes_Status(actionResult));
            Assert.IsType<UnauthorizedResult>(actionResult);
            ownModelFixture.HarnessUser = new(OwnModelFixture.Account, OwnModelFixture.Account, "session-token");

            actionResult = await ownModelFixture.Controller("{}", enabled: false).ServicesAsync();
            Assert.Equal(503, OwnModelRoutes_Status(actionResult));

            actionResult = await ownModelFixture.Controller("{}", harnessHost: new StubHarnessHost(ownModelFixture.HarnessUser)).ServicesAsync();
            Assert.Equal(404, OwnModelRoutes_Status(actionResult));
        }

        /// <summary>
        /// Tests the available models route: a new key of a known service lists its models without the key in the answer, a request without a content type is refused with 415, an unknown provider with 400, a key the service refuses with 422 and KeyRefused, a stored connection found by its id lists the same models, and a session that is not fresh is refused with 403 and SessionNotFresh without any request to the model service.
        /// </summary>
        [Fact]
        public async Task OwnModelRoutes_Available()
        {
            using OwnModelFixture ownModelFixture = new();

            ownModelFixture.ServiceAnswers.Enqueue((HttpStatusCode.OK, "{\"data\":[{\"id\":\"model-x\"},{\"id\":\"model-y\"}]}", "application/json"));
            HarnessChatController harnessChatController = ownModelFixture.Controller("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}");
            IActionResult actionResult = await harnessChatController.AvailableModelsAsync(JsonNode.Parse("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}") as JsonObject);
            Assert.Equal(200, OwnModelRoutes_Status(actionResult));
            ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.DoesNotContain("sk-test-123456789", contentResult.Content);
            JsonObject jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            JsonArray jsonArray = Assert.IsType<JsonArray>(jsonObject["Models"]);
            Assert.Equal(2, jsonArray.Count);
            Assert.Equal("model-x", jsonArray[0]?.GetValue<string>());
            Assert.Equal("model-y", jsonArray[1]?.GetValue<string>());

            actionResult = await ownModelFixture.Controller("{}", contentType: null).AvailableModelsAsync(null);
            Assert.Equal(415, OwnModelRoutes_Status(actionResult));
            Assert.IsType<StatusCodeResult>(actionResult);

            actionResult = await ownModelFixture.Controller("{\"provider\":\"nope\",\"key\":\"sk-test-123456789\"}").AvailableModelsAsync(JsonNode.Parse("{\"provider\":\"nope\",\"key\":\"sk-test-123456789\"}") as JsonObject);
            Assert.Equal(400, OwnModelRoutes_Status(actionResult));
            Assert.IsType<BadRequestResult>(actionResult);

            ownModelFixture.ServiceAnswers.Enqueue((HttpStatusCode.Unauthorized, "{}", "application/json"));
            actionResult = await ownModelFixture.Controller("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}").AvailableModelsAsync(JsonNode.Parse("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}") as JsonObject);
            Assert.Equal(422, OwnModelRoutes_Status(actionResult));
            Assert.Contains("KeyRefused", Assert.IsType<ContentResult>(actionResult).Content);

            ownModelFixture.ServiceAnswers.Enqueue((HttpStatusCode.OK, "{\"data\":[{\"id\":\"model-x\"},{\"id\":\"model-y\"}]}", "application/json"));
            actionResult = await ownModelFixture.Controller("{\"id\":\"" + ownModelFixture.Id.ToString("D") + "\"}").AvailableModelsAsync(JsonNode.Parse("{\"id\":\"" + ownModelFixture.Id.ToString("D") + "\"}") as JsonObject);
            Assert.Equal(200, OwnModelRoutes_Status(actionResult));
            contentResult = Assert.IsType<ContentResult>(actionResult);
            jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            jsonArray = Assert.IsType<JsonArray>(jsonObject["Models"]);
            Assert.Equal(2, jsonArray.Count);
            Assert.Equal("model-x", jsonArray[0]?.GetValue<string>());
            Assert.Equal("model-y", jsonArray[1]?.GetValue<string>());

            ownModelFixture.Requests.Clear();
            ownModelFixture.AuthTime = DateTimeOffset.UtcNow.AddHours(-2);
            actionResult = await ownModelFixture.Controller("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}").AvailableModelsAsync(JsonNode.Parse("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}") as JsonObject);
            Assert.Equal(403, OwnModelRoutes_Status(actionResult));
            Assert.Contains("SessionNotFresh", Assert.IsType<ContentResult>(actionResult).Content);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.service.test", StringComparison.Ordinal));
        }

        /// <summary>
        /// Tests the hourly limit of the available models route: ten requests succeed, the eleventh is refused with 429 and a positive Retry-After header.
        /// </summary>
        [Fact]
        public async Task OwnModelRoutes_Available_Limit()
        {
            using OwnModelFixture ownModelFixture = new();

            for (int i = 0; i < 10; i++)
            {
                ownModelFixture.ServiceAnswers.Enqueue((HttpStatusCode.OK, "{\"data\":[{\"id\":\"model-x\"},{\"id\":\"model-y\"}]}", "application/json"));
            }

            for (int i = 0; i < 10; i++)
            {
                HarnessChatController harnessChatController = ownModelFixture.Controller("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}");
                IActionResult actionResult = await harnessChatController.AvailableModelsAsync(JsonNode.Parse("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}") as JsonObject);
                Assert.Equal(200, OwnModelRoutes_Status(actionResult));
            }

            HarnessChatController harnessChatController_Limited = ownModelFixture.Controller("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}");
            IActionResult actionResult_Limited = await harnessChatController_Limited.AvailableModelsAsync(JsonNode.Parse("{\"provider\":\"service\",\"key\":\"sk-test-123456789\"}") as JsonObject);
            Assert.Equal(429, OwnModelRoutes_Status(actionResult_Limited));
            Assert.Contains("TooManyRequests", Assert.IsType<ContentResult>(actionResult_Limited).Content);
            string? retryAfter = harnessChatController_Limited.HttpContext.Response.Headers["Retry-After"].ToString();
            Assert.False(string.IsNullOrWhiteSpace(retryAfter));
            Assert.True(int.TryParse(retryAfter, out int retryAfterSeconds));
            Assert.True(retryAfterSeconds > 0);
        }

        /// <summary>
        /// Tests the connection test route: a working model gives TestResult 1 and stores exactly that one status, an unknown connection is refused with 404 without any request to the model service, a limit from the service gives 503 and stores no status, and a connection sealed for another account is refused with 409 and KeyUnreadable.
        /// </summary>
        [Fact]
        public async Task OwnModelRoutes_Test()
        {
            using OwnModelFixture ownModelFixture = new();

            ownModelFixture.ServiceAnswers.Enqueue((HttpStatusCode.OK, "data: {\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"connection_test\",\"arguments\":\"{}\"}}]}}]}\n\ndata: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\ndata: [DONE]", "text/event-stream"));
            HarnessChatController harnessChatController = ownModelFixture.Controller("{}");
            IActionResult actionResult = await harnessChatController.TestModelAsync(ownModelFixture.Id);
            Assert.Equal(200, OwnModelRoutes_Status(actionResult));
            ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.Equal("{\"TestResult\":1}", contentResult.Content);
            Assert.Equal(new List<string?> { "{\"TestResult\":1}" }, ownModelFixture.StatusBodies);

            ownModelFixture.Requests.Clear();
            actionResult = await ownModelFixture.Controller("{}").TestModelAsync(Guid.NewGuid());
            Assert.Equal(404, OwnModelRoutes_Status(actionResult));
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.service.test", StringComparison.Ordinal));

            ownModelFixture.ServiceAnswers.Enqueue((HttpStatusCode.TooManyRequests, "{}", "application/json"));
            actionResult = await ownModelFixture.Controller("{}").TestModelAsync(ownModelFixture.Id);
            Assert.Equal(503, OwnModelRoutes_Status(actionResult));
            Assert.Empty(ownModelFixture.StatusBodies);

            ownModelFixture.SealFor("other@example.test");
            actionResult = await ownModelFixture.Controller("{}").TestModelAsync(ownModelFixture.Id);
            Assert.Equal(409, OwnModelRoutes_Status(actionResult));
            Assert.Contains("KeyUnreadable", Assert.IsType<ContentResult>(actionResult).Content);
        }

        /// <summary>
        /// Tests the keep-alive of a slow connection test: the controller writes the answer itself, the written text starts with a space and ends with the JSON result, and it parses to TestResult 1.
        /// </summary>
        [Fact]
        public async Task OwnModelRoutes_Test_Slow()
        {
            using OwnModelFixture ownModelFixture = new();

            ownModelFixture.ServiceDelay = TimeSpan.FromMilliseconds(500);
            ownModelFixture.ServiceAnswers.Enqueue((HttpStatusCode.OK, "data: {\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"connection_test\",\"arguments\":\"{}\"}}]}}]}\n\ndata: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\ndata: [DONE]", "text/event-stream"));
            HarnessChatController harnessChatController = ownModelFixture.Controller("{}", timeProvider: new FastTimeProvider());
            IActionResult actionResult = await harnessChatController.TestModelAsync(ownModelFixture.Id);
            Assert.IsType<EmptyResult>(actionResult);
            string written = OwnModelFixture.Written(harnessChatController);
            Assert.StartsWith(" ", written);
            Assert.EndsWith("{\"TestResult\":1}", written);
            JsonObject jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(written));
            Assert.Equal(1, jsonObject["TestResult"]?.GetValue<int>());
        }

        /// <summary>
        /// Tests the timeout of a connection test: when the model service never answers in time the test ends with TestResult 5 and stores exactly that one status.
        /// </summary>
        [Fact]
        public async Task OwnModelRoutes_Test_Timeout()
        {
            using OwnModelFixture ownModelFixture = new();

            ownModelFixture.ServiceDelay = TimeSpan.FromSeconds(30);
            HarnessChatController harnessChatController = ownModelFixture.Controller("{}", timeProvider: new FastTimeProvider());
            IActionResult actionResult = await harnessChatController.TestModelAsync(ownModelFixture.Id);
            Assert.Equal(200, OwnModelRoutes_Status(actionResult));
            string written = OwnModelFixture.Written(harnessChatController);
            Assert.EndsWith("{\"TestResult\":5}", written);
            Assert.Equal(new List<string?> { "{\"TestResult\":5}" }, ownModelFixture.StatusBodies);
        }

        /// <summary>
        /// Tests that a sign-in stamped slightly ahead by the user service's clock counts as fresh, and one far ahead does not.
        /// </summary>
        [Fact]
        public async Task OwnModelRoutes_ClockDifference()
        {
            using OwnModelFixture ownModelFixture = new();

            ownModelFixture.AuthTime = DateTimeOffset.UtcNow.AddSeconds(30);
            ownModelFixture.ServiceAnswers.Enqueue(OwnModelFixture.ToolAnswer());
            Assert.Equal(200, OwnModelRoutes_Status(await ownModelFixture.Controller("{}").TestModelAsync(ownModelFixture.Id)));

            ownModelFixture.AuthTime = DateTimeOffset.UtcNow.AddMinutes(10);
            IActionResult actionResult = await ownModelFixture.Controller("{}").TestModelAsync(ownModelFixture.Id);
            Assert.Equal(403, OwnModelRoutes_Status(actionResult));
            Assert.Contains("SessionNotFresh", Assert.IsType<ContentResult>(actionResult).Content);
        }

        private static int OwnModelRoutes_Status(IActionResult actionResult)
        {
            return (actionResult as IStatusCodeActionResult)?.StatusCode ?? 200;
        }
    }
}