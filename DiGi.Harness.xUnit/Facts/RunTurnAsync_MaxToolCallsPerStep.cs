using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using DiGi.Harness.Interfaces;
using System.Net;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the tool call limit of one step of <see cref="Modify.RunTurnAsync(Classes.Conversation?, HttpClient?, ProviderConfiguration?, IEnumerable{ITool}?, RunOptions?, Func{HarnessEvent, CancellationToken, Task}?, Func{Usage, CancellationToken, Task{string?}}?, CancellationToken)"/>: of 17 calls the first 16 run, the last is answered with an error so that no call stays unanswered, the results keep the order of the calls, and the turn goes on; 16 calls all run.
        /// </summary>
        [Fact]
        public async Task RunTurnAsync_MaxToolCallsPerStep()
        {
            foreach (int count in new[] { 16, 17 })
            {
                IEnumerable<string> toolCalls = Enumerable.Range(0, count).Select(x => $$$"""{"index":{{{x}}},"id":"call_{{{x}}}","function":{"name":"{{{Constants.ToolName.CallEndpoint}}}","arguments":"{}"}}""");

                StubHttpMessageHandler stubHttpMessageHandler = new();
                stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, $$$"""data: {"choices":[{"delta":{"tool_calls":[{{{string.Join(",", toolCalls)}}}]},"finish_reason":"tool_calls"}]}{{{"\n\n"}}}""");
                stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, Fixture("OpenAI_Answer.sse"));
                using HttpClient httpClient = new(stubHttpMessageHandler);

                RecordingTool recordingTool = new(Constants.ToolName.CallEndpoint, """{"type":"object","properties":{}}""", (toolUseContent, cancellationToken) => Task.FromResult("ok"));
                Classes.Conversation conversation = new("local", [new Message(Role.User, [new TextContent("Many calls")])]);
                TurnResult turnResult = await conversation.RunTurnAsync(httpClient, ProviderConfiguration_Local(), [recordingTool], null, null);

                Assert.Equal(ErrorCategory.Undefined, turnResult.ErrorCategory);
                Assert.Equal(16, recordingTool.Calls.Count);
                Assert.Equal(16, turnResult.ToolCalls);

                List<ToolResultContent> toolResultContents = [.. conversation.Messages[2].Contents!.OfType<ToolResultContent>()];
                Assert.Equal(Enumerable.Range(0, count).Select(x => $"call_{x}"), toolResultContents.Select(x => x.ToolUseId));
                Assert.Equal(count - 16, toolResultContents.Count(x => x.IsError));
                if (count == 17)
                {
                    Assert.True(toolResultContents[^1].IsError);
                    Assert.Contains("at most 16", toolResultContents[^1].Text);
                }
            }
        }
    }
}
