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
        /// Tests the tool-less final step of <see cref="Modify.RunTurnAsync(Classes.Conversation?, HttpClient?, ProviderConfiguration?, IEnumerable{ITool}?, RunOptions?, Func{HarnessEvent, CancellationToken, Task}?, Func{Usage, CancellationToken, Task{string?}}?, CancellationToken)"/> when the provider asks to wait (DiGi.GIS.WebAPI.UI#106 gap G3): after one tool call and the iteration limit, a final step answering 429 with <c>Retry-After</c> seconds keeps <see cref="ErrorCategory.TooManyRequests"/> and those seconds on its <see cref="ErrorEvent"/> instead of <see cref="ErrorCategory.MaxToolIterations"/>, and the message is not the "kept calling tools" iteration-limit text.
        /// </summary>
        [Fact]
        public async Task RunTurnAsync_FinalStep_RateLimitKept()
        {
            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, Fixture("Anthropic_ToolUse.sse"));
            stubHttpMessageHandler.Enqueue((httpRequestMessage, cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(20)) },
                Content = new StringContent("""{"error":{"code":"rate_limit_exceeded","message":"Rate limit reached"}}""", Encoding.UTF8, "application/json")
            }));
            using HttpClient httpClient = new(stubHttpMessageHandler);

            RecordingTool recordingTool = new(Constants.ToolName.CallEndpoint, InputSchema_Path, (toolUseContent, cancellationToken) => Task.FromResult("HTTP 200 OK\n1261"));

            Classes.Conversation conversation = new("anthropic", [new Message(Role.User, [new TextContent("How many buildings are in Kraków?")])]);
            List<HarnessEvent> harnessEvents = [];
            TurnResult turnResult = await conversation.RunTurnAsync(httpClient, ProviderConfiguration_Anthropic(), [recordingTool], new RunOptions { MaxToolIterations = 1 }, (harnessEvent, cancellationToken) =>
            {
                harnessEvents.Add(harnessEvent);
                return Task.CompletedTask;
            });

            Assert.Equal(ErrorCategory.TooManyRequests, turnResult.ErrorCategory);
            Assert.Contains("Rate limit reached", turnResult.ErrorMessage);
            Assert.DoesNotContain("kept calling tools", turnResult.ErrorMessage);
            Assert.Equal(2, turnResult.Steps);
            Assert.Equal(1, turnResult.ToolCalls);
            Assert.Single(recordingTool.Calls);

            ErrorEvent errorEvent = Assert.Single(harnessEvents.OfType<ErrorEvent>());
            Assert.Equal(ErrorCategory.TooManyRequests, errorEvent.ErrorCategory);
            Assert.Equal(20, errorEvent.RetryAfterSeconds);
        }

        /// <summary>
        /// Tests the tool-less final step of <see cref="Modify.RunTurnAsync(Classes.Conversation?, HttpClient?, ProviderConfiguration?, IEnumerable{ITool}?, RunOptions?, Func{HarnessEvent, CancellationToken, Task}?, Func{Usage, CancellationToken, Task{string?}}?, CancellationToken)"/> when the provider refuses the key (DiGi.GIS.WebAPI.UI#106 gap G3): after one tool call and the iteration limit, a final step answering 401 keeps <see cref="ErrorCategory.KeyRefused"/> and the provider's message instead of <see cref="ErrorCategory.MaxToolIterations"/>, and the message is not the "kept calling tools" iteration-limit text.
        /// </summary>
        [Fact]
        public async Task RunTurnAsync_FinalStep_KeyRefusedKept()
        {
            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, Fixture("Anthropic_ToolUse.sse"));
            stubHttpMessageHandler.Enqueue(HttpStatusCode.Unauthorized, """{"error":{"message":"Invalid API key"}}""", "application/json");
            using HttpClient httpClient = new(stubHttpMessageHandler);

            RecordingTool recordingTool = new(Constants.ToolName.CallEndpoint, InputSchema_Path, (toolUseContent, cancellationToken) => Task.FromResult("HTTP 200 OK\n1261"));

            Classes.Conversation conversation = new("anthropic", [new Message(Role.User, [new TextContent("How many buildings are in Kraków?")])]);
            List<HarnessEvent> harnessEvents = [];
            TurnResult turnResult = await conversation.RunTurnAsync(httpClient, ProviderConfiguration_Anthropic(), [recordingTool], new RunOptions { MaxToolIterations = 1 }, (harnessEvent, cancellationToken) =>
            {
                harnessEvents.Add(harnessEvent);
                return Task.CompletedTask;
            });

            Assert.Equal(ErrorCategory.KeyRefused, turnResult.ErrorCategory);
            Assert.Contains("Invalid API key", turnResult.ErrorMessage);
            Assert.DoesNotContain("kept calling tools", turnResult.ErrorMessage);
            Assert.Equal(2, turnResult.Steps);
            Assert.Equal(1, turnResult.ToolCalls);
            Assert.Single(recordingTool.Calls);

            ErrorEvent errorEvent = Assert.Single(harnessEvents.OfType<ErrorEvent>());
            Assert.Equal(ErrorCategory.KeyRefused, errorEvent.ErrorCategory);
        }

        /// <summary>
        /// Tests the tool-less final step of <see cref="Modify.RunTurnAsync(Classes.Conversation?, HttpClient?, ProviderConfiguration?, IEnumerable{ITool}?, RunOptions?, Func{HarnessEvent, CancellationToken, Task}?, Func{Usage, CancellationToken, Task{string?}}?, CancellationToken)"/> when the daily budget is used up (DiGi.GIS.WebAPI.UI#106 gap G3): a final step whose completion carries usage but no usable message calls the usage hook and ends with <see cref="ErrorCategory.DailyLimit"/> and the hook's message instead of <see cref="ErrorCategory.MaxToolIterations"/> and the "kept calling tools" iteration-limit text.
        /// </summary>
        [Fact]
        public async Task RunTurnAsync_FinalStep_DailyLimitKept()
        {
            string[] errorLines =
            [
                """data: {"type":"message_start","message":{"id":"msg_02","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"usage":{"input_tokens":200,"output_tokens":1}}}""",
                """data: {"type":"error","error":{"type":"invalid_request_error","message":"The request was refused."}}"""
            ];

            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, Fixture("Anthropic_ToolUse.sse"));
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, string.Join("\n\n", errorLines) + "\n\n");
            using HttpClient httpClient = new(stubHttpMessageHandler);

            RecordingTool recordingTool = new(Constants.ToolName.CallEndpoint, InputSchema_Path, (toolUseContent, cancellationToken) => Task.FromResult("HTTP 200 OK\n1261"));

            string message_Stop = "You have used today's 2 messages with your own models. It continues tomorrow at 00:00 UTC.";
            int count_Usage = 0;

            Classes.Conversation conversation = new("anthropic", [new Message(Role.User, [new TextContent("How many buildings are in Kraków?")])]);
            List<HarnessEvent> harnessEvents = [];
            TurnResult turnResult = await conversation.RunTurnAsync(httpClient, ProviderConfiguration_Anthropic(), [recordingTool], new RunOptions { MaxToolIterations = 1 }, (harnessEvent, cancellationToken) =>
            {
                harnessEvents.Add(harnessEvent);
                return Task.CompletedTask;
            }, (usage, cancellationToken_Usage) =>
            {
                // The first request only spends the budget; the daily limit is signalled on the tool-less final step.
                count_Usage++;
                return Task.FromResult<string?>(count_Usage == 2 ? message_Stop : null);
            });

            Assert.Equal(2, count_Usage);
            Assert.Equal(ErrorCategory.DailyLimit, turnResult.ErrorCategory);
            Assert.Equal(message_Stop, turnResult.ErrorMessage);
            Assert.Equal(2, turnResult.Steps);
            Assert.Equal(1, turnResult.ToolCalls);
            Assert.Single(recordingTool.Calls);

            ErrorEvent errorEvent = Assert.Single(harnessEvents.OfType<ErrorEvent>());
            Assert.Equal(ErrorCategory.DailyLimit, errorEvent.ErrorCategory);
        }
    }
}
