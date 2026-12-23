using DiGi.Harness.Enums;
using DiGi.Harness.WebAPI.Classes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

namespace DiGi.Harness.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the configuration route: with access 3 the providers are digi and the own model and the default is digi, with ModelIsDefault true the default is the own model, with access 2 the only provider is the own model and it is the default, with access 1, 0, 9 or null Enabled is false, and the content never contains the key.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Configuration()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");

            ownModelFixture.AssistantAccess = 3;
            IActionResult actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
            Assert.Equal(200, OwnModelChat_Status(actionResult));
            ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.DoesNotContain(OwnModelFixture.Key, contentResult.Content);
            JsonObject jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            Assert.Equal("digi", jsonObject["DefaultProviderName"]?.GetValue<string>());
            JsonArray jsonArray = Assert.IsType<JsonArray>(jsonObject["Providers"]);
            Assert.Equal(2, jsonArray.Count);
            Assert.Equal("digi", jsonArray[0]?["Name"]?.GetValue<string>());
            Assert.Equal(ownProviderName, jsonArray[1]?["Name"]?.GetValue<string>());

            ownModelFixture.ModelIsDefault = true;
            actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
            Assert.Equal(200, OwnModelChat_Status(actionResult));
            contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.DoesNotContain(OwnModelFixture.Key, contentResult.Content);
            jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            Assert.Equal(ownProviderName, jsonObject["DefaultProviderName"]?.GetValue<string>());
            ownModelFixture.ModelIsDefault = false;

            ownModelFixture.AssistantAccess = 2;
            actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
            Assert.Equal(200, OwnModelChat_Status(actionResult));
            contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.DoesNotContain(OwnModelFixture.Key, contentResult.Content);
            jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            Assert.Equal(ownProviderName, jsonObject["DefaultProviderName"]?.GetValue<string>());
            jsonArray = Assert.IsType<JsonArray>(jsonObject["Providers"]);
            Assert.Single(jsonArray);
            Assert.Equal(ownProviderName, jsonArray[0]?["Name"]?.GetValue<string>());

            ownModelFixture.AssistantAccess = 1;
            actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
            Assert.Equal(200, OwnModelChat_Status(actionResult));
            contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.DoesNotContain(OwnModelFixture.Key, contentResult.Content);
            jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            Assert.False(jsonObject["Enabled"]?.GetValue<bool>());

            ownModelFixture.AssistantAccess = 0;
            actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
            Assert.Equal(200, OwnModelChat_Status(actionResult));
            contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.DoesNotContain(OwnModelFixture.Key, contentResult.Content);
            jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            Assert.False(jsonObject["Enabled"]?.GetValue<bool>());

            ownModelFixture.AssistantAccess = 9;
            actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
            Assert.Equal(200, OwnModelChat_Status(actionResult));
            contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.DoesNotContain(OwnModelFixture.Key, contentResult.Content);
            jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            Assert.False(jsonObject["Enabled"]?.GetValue<bool>());

            ownModelFixture.AssistantAccess = null;
            actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
            Assert.Equal(200, OwnModelChat_Status(actionResult));
            contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.DoesNotContain(OwnModelFixture.Key, contentResult.Content);
            jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            Assert.False(jsonObject["Enabled"]?.GetValue<bool>());
        }

        /// <summary>
        /// Tests the display name of an own connection: the name the user gave it is cut at 60 characters whatever its length - a name of 60 is shown as it is, one of 61 or 80 as its first 60 - and the service follows in parentheses.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_DisplayName()
        {
            foreach (int length in new[] { 60, 61, 80 })
            {
                using OwnModelFixture ownModelFixture = new() { ConnectionName = new string('n', length) };
                string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");

                IActionResult actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
                Assert.Equal(200, OwnModelChat_Status(actionResult));
                JsonObject jsonObject = JsonNode.Parse(Assert.IsType<ContentResult>(actionResult).Content!)!.AsObject();
                JsonArray jsonArray = jsonObject["Providers"]!.AsArray();
                JsonObject jsonObject_Own = Assert.IsType<JsonObject>(jsonArray.Single(x => x?["Name"]?.GetValue<string>() == ownProviderName));
                Assert.Equal(new string('n', 60) + " (Service)", jsonObject_Own["DisplayName"]?.GetValue<string>());
            }
        }

        /// <summary>
        /// Tests the session route: access 2 asking for digi is refused with 403 and NoDiGiModels, an unknown own model is refused with 410, the own model gives 200 with its provider name, access 1 is refused with 403 and NoAccess and a null access gives 503.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Sessions()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");

            ownModelFixture.AssistantAccess = 2;
            HarnessChatController harnessChatController = ownModelFixture.Controller("{}");
            IActionResult actionResult = await harnessChatController.CreateSessionAsync(new JsonObject { ["Provider"] = "digi" });
            Assert.Equal(403, OwnModelChat_Status(actionResult));
            Assert.Contains("NoDiGiModels", Assert.IsType<ContentResult>(actionResult).Content);

            harnessChatController = ownModelFixture.Controller("{}");
            actionResult = await harnessChatController.CreateSessionAsync(new JsonObject { ["Provider"] = "own:" + Guid.NewGuid().ToString("D") });
            Assert.Equal(410, OwnModelChat_Status(actionResult));

            harnessChatController = ownModelFixture.Controller("{}");
            actionResult = await harnessChatController.CreateSessionAsync(new JsonObject { ["Provider"] = ownProviderName });
            Assert.Equal(200, OwnModelChat_Status(actionResult));
            ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
            JsonObject jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            Assert.Equal(ownProviderName, jsonObject["ProviderName"]?.GetValue<string>());

            ownModelFixture.AssistantAccess = 1;
            harnessChatController = ownModelFixture.Controller("{}");
            actionResult = await harnessChatController.CreateSessionAsync(new JsonObject { ["Provider"] = ownProviderName });
            Assert.Equal(403, OwnModelChat_Status(actionResult));
            Assert.Contains("NoAccess", Assert.IsType<ContentResult>(actionResult).Content);

            ownModelFixture.AssistantAccess = null;
            harnessChatController = ownModelFixture.Controller("{}");
            actionResult = await harnessChatController.CreateSessionAsync(new JsonObject { ["Provider"] = ownProviderName });
            Assert.Equal(503, OwnModelChat_Status(actionResult));
        }

        /// <summary>
        /// Tests a message to the own model: it streams with 200 and the text contains Hello and no key, the usage count comes before the model request, the own usage becomes one message and fifteen tokens while the operator's stays zero, the status body contains Used and there is no request to the operator's model service.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, ownProviderName);

            ownModelFixture.ServiceAnswers.Enqueue(OwnModelFixture.TextAnswer());
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(200, status);
            Assert.Contains("Hello", text);
            Assert.DoesNotContain(OwnModelFixture.Key, text);
            Assert.Equal(string.Empty, retryAfter);

            List<(string Method, string Url, string? Body)> usageRequests = [.. ownModelFixture.Requests.Where(x => x.Url.StartsWith("https://user.test/user/assistant/usage", StringComparison.Ordinal))];
            List<(string Method, string Url, string? Body)> modelRequests = [.. ownModelFixture.Requests.Where(x => x.Url.StartsWith("https://api.", StringComparison.Ordinal))];
            Assert.NotEmpty(usageRequests);
            Assert.NotEmpty(modelRequests);
            Assert.StartsWith("https://user.test/user/assistant/usage", usageRequests[0].Url, StringComparison.Ordinal);
            Assert.StartsWith("https://api.", modelRequests[0].Url, StringComparison.Ordinal);
            Assert.True(ownModelFixture.Requests.IndexOf(usageRequests[0]) < ownModelFixture.Requests.IndexOf(modelRequests[0]));
            Assert.Equal((1, 15), ownModelFixture.Usage_Own);
            Assert.Equal((0, 0), ownModelFixture.Usage);
            Assert.Contains("Used", ownModelFixture.StatusBodies.FirstOrDefault());
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.digi.test", StringComparison.Ordinal));
        }

        /// <summary>
        /// Tests a message after the own model was removed: with ModelListed false the message is refused with 410 and with ModelService gone it is refused with 409 and ServiceRemoved, and in neither case is a model request made.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_Removed()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, ownProviderName);

            ownModelFixture.ModelListed = false;
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(410, status);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));

            ownModelFixture.ModelListed = true;
            ownModelFixture.ModelService = "gone";
            (status, text, retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(409, status);
            Assert.Contains("ServiceRemoved", text);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));
        }

        /// <summary>
        /// Tests a message to a digi session after the access was lowered: with access 3 the session is created, then with access 2 the message is refused with 403 and NoDiGiModels and no model request is made.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_Access()
        {
            using OwnModelFixture ownModelFixture = new();
            ownModelFixture.AssistantAccess = 3;
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, "digi");

            ownModelFixture.AssistantAccess = 2;
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(403, status);
            Assert.Contains("NoDiGiModels", text);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));
        }

        /// <summary>
        /// Tests the daily limit of an own model: with Usage_Own at the limit the message gives 429 with DailyLimit and the whole sentence You have used today's 200 messages with your own models. It continues tomorrow at 00:00 UTC. (not merely its 200 messages part), a positive Retry-After, no model request is made and the usage stays unchanged, and with the limit raised to 201 one enqueued answer gives 200, while a race of five with Usage_Own at 199 gives 429.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_DailyLimit()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, ownProviderName);

            ownModelFixture.Usage_Own = (200, 0);
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(429, status);
            Assert.Contains("DailyLimit", text);
            Assert.Contains("200 messages", text);
            JsonObject jsonObject_Refusal = Assert.IsType<JsonObject>(JsonNode.Parse(text));
            Assert.Equal("You have used today's 200 messages with your own models. It continues tomorrow at 00:00 UTC.", jsonObject_Refusal["Message"]?.GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(retryAfter));
            Assert.True(int.TryParse(retryAfter, out int retryAfterSeconds));
            Assert.True(retryAfterSeconds > 0);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));
            Assert.Equal((200, 0), ownModelFixture.Usage_Own);

            ownModelFixture.Limits["assistant.ownMessagesPerDay"] = 201;
            ownModelFixture.ServiceAnswers.Enqueue(OwnModelFixture.TextAnswer());
            (status, text, retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(200, status);

            ownModelFixture.UsageRace = 5;
            ownModelFixture.Usage_Own = (199, 0);
            ownModelFixture.Limits["assistant.ownMessagesPerDay"] = 200;
            (status, text, retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(429, status);
            Assert.Contains("DailyLimit", text);
        }

        /// <summary>
        /// Tests an unreadable limit: with UsageFails true the message gives 503, and with UsageFails false and the hourly limit removed the message gives 503, and in neither case is a model request made.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_Unreadable()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, ownProviderName);

            ownModelFixture.UsageFails = true;
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(503, status);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));

            ownModelFixture.UsageFails = false;
            ownModelFixture.Limits.Remove("assistant.messagesPerHour");
            (status, text, retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(503, status);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));
        }

        /// <summary>
        /// Tests the daily limit of a digi model: with the daily limit at 0 the message gives 403, and back at 100 with Usage at 100000 tokens the message gives 429 with DailyLimit, and in neither case is a model request made.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_DiGiLimits()
        {
            using OwnModelFixture ownModelFixture = new();
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, "digi");

            ownModelFixture.Limits["assistant.messagesPerDay"] = 0;
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(403, status);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));

            ownModelFixture.Limits["assistant.messagesPerDay"] = 100;
            ownModelFixture.Usage = (0, 100000);
            (status, text, retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(429, status);
            Assert.Contains("DailyLimit", text);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));
        }

        /// <summary>
        /// Tests the hourly limit: with one message per hour the first message of an own session gives 200, the second gives 429 with HourlyLimit and there is exactly one model request. The configuration names the counted messages: none before, one after, the refused one left out.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_HourlyLimit()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, ownProviderName);
            ownModelFixture.Limits["assistant.messagesPerHour"] = 1;
            Assert.Equal(0, await OwnModelChat_HourMessagesAsync(ownModelFixture));

            ownModelFixture.ServiceAnswers.Enqueue(OwnModelFixture.TextAnswer());
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(200, status);

            (status, text, retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(429, status);
            Assert.Contains("HourlyLimit", text);
            Assert.Equal(1, ownModelFixture.Requests.Count(x => x.Url.StartsWith("https://api.", StringComparison.Ordinal)));
            Assert.Equal(1, await OwnModelChat_HourMessagesAsync(ownModelFixture));
        }

        /// <summary>
        /// Tests that only the requests of the last hour are counted, that counting adds none, and that an unknown account and a missing store count as zero.
        /// </summary>
        [Fact]
        public void Query_RequestCount()
        {
            RequestLimitStore requestLimitStore = new();
            DateTimeOffset now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            Assert.True(requestLimitStore.TryAddRequest("anna", 5, now.AddMinutes(-60), out _));
            Assert.True(requestLimitStore.TryAddRequest("anna", 5, now.AddMinutes(-59), out _));
            Assert.True(requestLimitStore.TryAddRequest("anna", 5, now.AddMinutes(-1), out _));

            Assert.Equal(2, requestLimitStore.RequestCount("anna", now));
            Assert.Equal(2, requestLimitStore.RequestCount("anna", now));
            Assert.Equal(0, requestLimitStore.RequestCount("anna", now.AddHours(2)));
            Assert.Equal(0, requestLimitStore.RequestCount("piotr", now));
            Assert.Equal(0, ((RequestLimitStore?)null).RequestCount("anna", now));
        }

        private static async Task<int?> OwnModelChat_HourMessagesAsync(OwnModelFixture ownModelFixture)
        {
            IActionResult actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();

            return JsonNode.Parse(Assert.IsType<ContentResult>(actionResult).Content!)!["HourMessages"]?.GetValue<int>();
        }

        /// <summary>
        /// Tests the token budget of a digi model: with twelve tokens per day and one tool answer the turn streams, the text contains DailyLimit, there is exactly one model request and the used tokens are fifteen.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_TokenBudget()
        {
            using OwnModelFixture ownModelFixture = new();
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, "digi");
            ownModelFixture.Limits["assistant.tokensPerDay"] = 12;

            ownModelFixture.ServiceAnswers.Enqueue(OwnModelFixture.ToolAnswer());
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(200, status);
            Assert.Contains("\"ErrorCategory\":" + ((int)ErrorCategory.DailyLimit).ToString(CultureInfo.InvariantCulture), text);
            Assert.Contains("It continues tomorrow at 00:00 UTC.", text);
            Assert.Equal(1, ownModelFixture.Requests.Count(x => x.Url.StartsWith("https://api.", StringComparison.Ordinal)));
            Assert.Equal(15, ownModelFixture.Usage.Tokens);
        }

        /// <summary>
        /// Tests that a refused key does not fall back: with an unauthorized answer the text contains KeyRefused, there is exactly one model request and none to the operator's model service.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_NoFallback()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, ownProviderName);

            ownModelFixture.ServiceAnswers.Enqueue((HttpStatusCode.Unauthorized, "{}", "application/json"));
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Contains("\"ErrorCategory\":" + ((int)ErrorCategory.KeyRefused).ToString(CultureInfo.InvariantCulture), text);
            Assert.Equal(1, ownModelFixture.Requests.Count(x => x.Url.StartsWith("https://api.", StringComparison.Ordinal)));
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.digi.test", StringComparison.Ordinal));
        }

        /// <summary>
        /// Tests that a model tested as chat only is offered no tools, and a working one is offered the host's.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_ChatOnly()
        {
            using OwnModelFixture ownModelFixture = new();
            ownModelFixture.Tools.Add(new OwnModelTool());
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, "own:" + ownModelFixture.Id.ToString("D"));

            ownModelFixture.ServiceAnswers.Enqueue(OwnModelFixture.TextAnswer());
            await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Contains("own_tool", ownModelFixture.Requests.Last(x => x.Url.StartsWith("https://api.", StringComparison.Ordinal)).Body);

            ownModelFixture.ModelTestResult = 2;
            ownModelFixture.ServiceAnswers.Enqueue(OwnModelFixture.TextAnswer());
            await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.DoesNotContain("own_tool", ownModelFixture.Requests.Last(x => x.Url.StartsWith("https://api.", StringComparison.Ordinal)).Body);
        }

        /// <summary>
        /// Tests the renewal of the server secrets: after AddSecret a message still works, the status body contains Version 2 and Hint 6789 and no request body contains the key.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Message_KeyRenewal()
        {
            using OwnModelFixture ownModelFixture = new();
            string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, ownProviderName);

            ownModelFixture.AddSecret();
            ownModelFixture.ServiceAnswers.Enqueue(OwnModelFixture.TextAnswer());
            (int status, string text, string retryAfter) = await OwnModelChat_MessageAsync(ownModelFixture, sessionId);
            Assert.Equal(200, status);
            Assert.Contains("\"Version\":2", ownModelFixture.StatusBodies.FirstOrDefault());
            Assert.Contains("\"Hint\":\"6789\"", ownModelFixture.StatusBodies.FirstOrDefault());
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Body?.Contains(OwnModelFixture.Key, StringComparison.Ordinal) == true);
        }

        /// <summary>
        /// Tests that the chat's POST routes take JSON only: a request without a content type, a form and plain text answer 415 and reach neither the user service nor a model.
        /// </summary>
        /// <param name="contentType">The content type of the request.</param>
        [Theory]
        [InlineData(null)]
        [InlineData("text/plain")]
        [InlineData("application/x-www-form-urlencoded")]
        public async Task OwnModelChat_JsonOnly(string? contentType)
        {
            using OwnModelFixture ownModelFixture = new();
            string sessionId = await OwnModelChat_SessionAsync(ownModelFixture, "digi");
            ownModelFixture.Requests.Clear();

            Assert.Equal(415, OwnModelChat_Status(await ownModelFixture.Controller("{}", contentType).CreateSessionAsync(new JsonObject { ["Provider"] = "digi" })));
            Assert.Equal(415, OwnModelChat_Status(await ownModelFixture.Controller("{}", contentType).MessageAsync(sessionId, new JsonObject { ["Text"] = "Hi" })));
            Assert.Equal(415, OwnModelChat_Status(await ownModelFixture.Controller("{}", contentType).ToolResultAsync(sessionId, new JsonObject { ["ToolUseId"] = "call_1" })));
            Assert.Empty(ownModelFixture.Requests);
        }

        private static int OwnModelChat_Status(IActionResult actionResult)
        {
            return (actionResult as IStatusCodeActionResult)?.StatusCode ?? 200;
        }

        private static async Task<string> OwnModelChat_SessionAsync(OwnModelFixture ownModelFixture, string provider)
        {
            HarnessChatController harnessChatController = ownModelFixture.Controller("{}");
            IActionResult actionResult = await harnessChatController.CreateSessionAsync(new JsonObject { ["Provider"] = provider });
            ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
            JsonObject jsonObject = Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
            return jsonObject["Id"]?.GetValue<string>() ?? string.Empty;
        }

        private static async Task<(int Status, string Text, string RetryAfter)> OwnModelChat_MessageAsync(OwnModelFixture ownModelFixture, string sessionId)
        {
            HarnessChatController harnessChatController = ownModelFixture.Controller("{}");
            IActionResult actionResult = await harnessChatController.MessageAsync(sessionId, new JsonObject { ["Text"] = "Hi" });
            int status = OwnModelChat_Status(actionResult);
            string text = actionResult is ContentResult contentResult ? contentResult.Content ?? string.Empty : OwnModelFixture.Written(harnessChatController);
            string retryAfter = harnessChatController.HttpContext.Response.Headers["Retry-After"].ToString();
            return (status, text, retryAfter);
        }
    }
}