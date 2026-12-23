using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using DiGi.Harness.Interfaces;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the usage hook of <see cref="Modify.RunTurnAsync(Classes.Conversation?, HttpClient?, ProviderConfiguration?, IEnumerable{ITool}?, RunOptions?, Func{HarnessEvent, CancellationToken, Task}?, Func{Usage, CancellationToken, Task{string?}}?, CancellationToken)"/>: a text after the first request stops the turn with ErrorCategory.DailyLimit after exactly one request, the tool never runs and every tool call gets a tool result; a text on a plain text answer ends the turn with ErrorCategory.Undefined; null lets the tool run and a second request follow, the hook seeing InputTokens 100 on its first call.
        /// </summary>
        [Fact]
        public async Task RunTurnAsync_UsageLimit()
        {
            ProviderConfiguration providerConfiguration = new("local", "Local", Protocol.OpenAI, "http://localhost:1234/v1", "model-x", null, null, 0, null, false, false, false, true);

            string[] toolCallLines =
            [
                """data: {"choices":[{"index":0,"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"record","arguments":"{}"}}]}}]}""",
                """data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}""",
                """data: {"choices":[],"usage":{"prompt_tokens":100,"completion_tokens":5}}""",
                "data: [DONE]"
            ];
            string[] answerLines_Done =
            [
                """data: {"choices":[{"index":0,"delta":{"role":"assistant","content":"Done"}}]}""",
                """data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}""",
                """data: {"choices":[],"usage":{"prompt_tokens":110,"completion_tokens":5}}""",
                "data: [DONE]"
            ];

            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, string.Join("\n\n", toolCallLines) + "\n\n");
            using HttpClient httpClient = new(stubHttpMessageHandler, false);

            RecordingTool recordingTool = new("record", """{"type":"object","properties":{}}""", (toolUseContent, cancellationToken) => Task.FromResult("ok"));
            List<HarnessEvent> harnessEvents = [];
            Classes.Conversation conversation = new("local", [new Message(Role.User, [new TextContent("Call the tool")])]);
            TurnResult turnResult = await conversation.RunTurnAsync(httpClient, providerConfiguration, [recordingTool], null, (harnessEvent, cancellationToken) => { harnessEvents.Add(harnessEvent); return Task.CompletedTask; }, (usage, cancellationToken) => Task.FromResult<string?>("Daily tokens used up."));

            Assert.Single(stubHttpMessageHandler.Requests);
            Assert.Empty(recordingTool.Calls);
            Assert.Equal(ErrorCategory.DailyLimit, turnResult.ErrorCategory);
            Assert.Equal("Daily tokens used up.", turnResult.ErrorMessage);
            Assert.Contains(harnessEvents, x => x is ErrorEvent errorEvent && errorEvent.ErrorCategory == ErrorCategory.DailyLimit);

            List<ToolResultContent> toolResultContents = [.. conversation.Messages.SelectMany(x => x.Contents ?? []).OfType<ToolResultContent>()];
            Assert.Single(toolResultContents);
            Assert.Equal("call_1", toolResultContents[0].ToolUseId);

            StubHttpMessageHandler stubHttpMessageHandler_Text = new();
            stubHttpMessageHandler_Text.Enqueue(HttpStatusCode.OK, string.Join("\n\n", answerLines_Done) + "\n\n");
            using HttpClient httpClient_Text = new(stubHttpMessageHandler_Text, false);

            Classes.Conversation conversation_Text = new("local", [new Message(Role.User, [new TextContent("Say hello")])]);
            int count_Text = 0;
            TurnResult turnResult_Text = await conversation_Text.RunTurnAsync(httpClient_Text, providerConfiguration, null, null, null, (usage, cancellationToken) =>
            {
                count_Text++;
                return Task.FromResult<string?>("Daily tokens used up.");
            });

            Assert.Equal(1, count_Text);
            Assert.Equal(ErrorCategory.Undefined, turnResult_Text.ErrorCategory);

            StubHttpMessageHandler stubHttpMessageHandler_Null = new();
            stubHttpMessageHandler_Null.Enqueue(HttpStatusCode.OK, string.Join("\n\n", toolCallLines) + "\n\n");
            stubHttpMessageHandler_Null.Enqueue(HttpStatusCode.OK, string.Join("\n\n", answerLines_Done) + "\n\n");
            using HttpClient httpClient_Null = new(stubHttpMessageHandler_Null, false);

            RecordingTool recordingTool_Null = new("record", """{"type":"object","properties":{}}""", (toolUseContent, cancellationToken) => Task.FromResult("ok"));
            List<Usage> usages = [];
            Classes.Conversation conversation_Null = new("local", [new Message(Role.User, [new TextContent("Call the tool")])]);
            await conversation_Null.RunTurnAsync(httpClient_Null, providerConfiguration, [recordingTool_Null], null, null, (usage, cancellationToken) => { usages.Add(usage); return Task.FromResult<string?>(null); });

            Assert.Equal(2, stubHttpMessageHandler_Null.Requests.Count);
            Assert.Single(recordingTool_Null.Calls);
            Assert.Equal(2, usages.Count);
            Assert.Equal(100, usages[0].InputTokens);
        }

        /// <summary>
        /// Tests the error mapping of <see cref="Modify.RunTurnAsync(Classes.Conversation?, HttpClient?, ProviderConfiguration?, IEnumerable{ITool}?, RunOptions?, Func{HarnessEvent, CancellationToken, Task}?, Func{Usage, CancellationToken, Task{string?}}?, CancellationToken)"/>: a 429 with Retry-After: 20 emits an ErrorEvent with ErrorCategory.TooManyRequests and RetryAfterSeconds 20, a 404 model_not_found emits ErrorCategory.ModelNotFound.
        /// </summary>
        [Fact]
        public async Task RunTurnAsync_UsageLimit_RetryAfter()
        {
            ProviderConfiguration providerConfiguration = new("local", "Local", Protocol.OpenAI, "http://localhost:1234/v1", "model-x", null, null, 0, null, false, false, false, true);

            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue((httpRequestMessage, cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(20)) },
                Content = new StringContent("""{"error":{"code":"rate_limit_exceeded","message":"Rate limit reached"}}""", Encoding.UTF8, "application/json")
            }));
            using HttpClient httpClient = new(stubHttpMessageHandler, false);

            Classes.Conversation conversation = new("local", [new Message(Role.User, [new TextContent("Hello")])]);
            List<HarnessEvent> harnessEvents = [];
            await conversation.RunTurnAsync(httpClient, providerConfiguration, null, null, (harnessEvent, cancellationToken) => { harnessEvents.Add(harnessEvent); return Task.CompletedTask; }, null);

            ErrorEvent? errorEvent = harnessEvents.OfType<ErrorEvent>().FirstOrDefault();
            Assert.NotNull(errorEvent);
            Assert.Equal(ErrorCategory.TooManyRequests, errorEvent.ErrorCategory);
            Assert.Equal(20, errorEvent.RetryAfterSeconds);

            StubHttpMessageHandler stubHttpMessageHandler_NotFound = new();
            stubHttpMessageHandler_NotFound.Enqueue(HttpStatusCode.NotFound, """{"error":{"code":"model_not_found","message":"The model `model-x` does not exist"}}""", "application/json");
            using HttpClient httpClient_NotFound = new(stubHttpMessageHandler_NotFound, false);

            Classes.Conversation conversation_NotFound = new("local", [new Message(Role.User, [new TextContent("Hello")])]);
            List<HarnessEvent> harnessEvents_NotFound = [];
            await conversation_NotFound.RunTurnAsync(httpClient_NotFound, providerConfiguration, null, null, (harnessEvent, cancellationToken) => { harnessEvents_NotFound.Add(harnessEvent); return Task.CompletedTask; }, null);

            ErrorEvent? errorEvent_NotFound = harnessEvents_NotFound.OfType<ErrorEvent>().FirstOrDefault();
            Assert.NotNull(errorEvent_NotFound);
            Assert.Equal(ErrorCategory.ModelNotFound, errorEvent_NotFound.ErrorCategory);
        }
    }
}