using DiGi.Harness.Enums;
using DiGi.Harness.WebAPI.Classes;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Text.Json.Nodes;

namespace DiGi.Harness.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the categories of the harness reach the client unchanged, for each kind a provider answers with: a 401 arrives as an <c>ErrorEvent</c> of <c>KeyRefused</c>, a 402 as <c>LimitReached</c>, a 429 as <c>TooManyRequests</c>, a 400 as <c>RequestRefused</c>, a 500 as <c>UpstreamFault</c>, and the <c>TurnCompletedEvent</c> that ends the turn carries the same category in the <c>TurnResult</c> the client reads. The turn still ends with the completed event, after the error.
        /// <para>This is what the client in DiGi-Organization/DiGi.GIS.WebAPI.UI#106 words its messages from: if the stream hid or renamed a kind, every message would have to guess which failure it is looking at.</para>
        /// </summary>
        [Fact]
        public async Task HarnessChatController_ErrorCategories()
        {
            foreach ((HttpStatusCode httpStatusCode, ErrorCategory errorCategory) in new (HttpStatusCode, ErrorCategory)[]
            {
                (HttpStatusCode.Unauthorized, ErrorCategory.KeyRefused),
                (HttpStatusCode.PaymentRequired, ErrorCategory.LimitReached),
                (HttpStatusCode.TooManyRequests, ErrorCategory.TooManyRequests),
                (HttpStatusCode.BadRequest, ErrorCategory.RequestRefused),
                (HttpStatusCode.InternalServerError, ErrorCategory.UpstreamFault),
            })
            {
                ChatSessionStore chatSessionStore = new(TimeSpan.FromHours(1), 5);
                using StubHttpClientFactory stubHttpClientFactory = new();
                stubHttpClientFactory.Enqueue(httpStatusCode, $"{{\"error\":{{\"message\":\"the provider answered {(int)httpStatusCode}\"}}}}");
                StubHarnessHost stubHarnessHost = new(new HarnessUser("anna@example.test", "Anna", "token-anna"));

                string sessionId = JsonNode.Parse(Assert.IsType<ContentResult>(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubHarnessHost, stubHttpClientFactory).CreateSessionAsync(null)).Content!)!["Id"]!.GetValue<string>();

                HarnessChatController harnessChatController = Controller(HarnessConfiguration_Test(), chatSessionStore, stubHarnessHost, stubHttpClientFactory);
                IActionResult actionResult = await harnessChatController.MessageAsync(sessionId, new JsonObject { ["Text"] = "How many counties?" });
                Assert.IsType<EmptyResult>(actionResult);
                Assert.Equal("text/event-stream; charset=utf-8", harnessChatController.HttpContext.Response.ContentType);

                List<JsonObject> events = Events(harnessChatController);
                List<string> typeNames = events.ConvertAll(TypeName);

                JsonObject errorEvent = Assert.Single(events, x => TypeName(x) == "ErrorEvent");
                Assert.Equal((int)errorCategory, errorEvent["ErrorCategory"]!.GetValue<int>());

                JsonObject turnCompletedEvent = Assert.Single(events, x => TypeName(x) == "TurnCompletedEvent");
                JsonObject turnResult = Assert.IsType<JsonObject>(turnCompletedEvent["TurnResult"]);
                Assert.Equal((int)errorCategory, turnResult["ErrorCategory"]!.GetValue<int>());

                // The turn always ends with the completed event, after the error, whatever went wrong upstream.
                Assert.Equal("TurnCompletedEvent", typeNames[^1]);
                Assert.Equal("ErrorEvent", typeNames[^2]);
                Assert.Single(chatSessionStore.ChatSessions[sessionId].Conversation.Messages);
                Assert.Equal(1, stubHttpClientFactory.Count);
            }
        }
    }
}
