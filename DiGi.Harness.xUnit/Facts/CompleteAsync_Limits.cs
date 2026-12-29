using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using System.Net;
using System.Text.Json.Nodes;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        private const string Key_Test = "sk-proj-AbCdEf0123456789GhIjKlMnOpQrStUvWxYz";

        private static ProviderConfiguration ProviderConfiguration_Key(string key)
        {
            return new ProviderConfiguration("own", null, Protocol.OpenAI, "https://api.service.test/v1", "model", key, null, 0, null, false, false, false, true);
        }

        /// <summary>
        /// Tests that no error of <see cref="Modify.CompleteAsync(HttpClient?, ProviderConfiguration?, JsonObject?, Func{HarnessEvent, CancellationToken, Task}?, System.Diagnostics.Stopwatch?, Action{Usage}?, CancellationToken)"/> repeats the key, whether the service quotes it whole, masked or cut, in a failure body, in plain text or in an error inside the stream.
        /// </summary>
        [Fact]
        public async Task CompleteAsync_KeyRemoved()
        {
            string body_Long = string.Concat(new string('x', Constants.Default.MaxErrorCharacters - 20), " ", Key_Test);

            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.BadRequest, $$$"""{"error":{"message":"Incorrect API key provided: {{{Key_Test}}}. Create a new one."}}""", "application/json");
            stubHttpMessageHandler.Enqueue(HttpStatusCode.BadRequest, """{"error":{"message":"Incorrect API key provided: sk-proj-********************WxYz. Create a new one."}}""", "application/json");
            stubHttpMessageHandler.Enqueue(HttpStatusCode.BadRequest, body_Long, "text/plain");
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, $$$"""data: {"error":{"message":"Bad key {{{Key_Test}}} here"}}{{{"\n\n"}}}""");
            using HttpClient httpClient = new(stubHttpMessageHandler);

            for (int i = 0; i < 4; i++)
            {
                CompletionResult completionResult = await httpClient.CompleteAsync(ProviderConfiguration_Key(Key_Test), [], null, null);
                Assert.Equal(i < 2 ? ErrorCategory.KeyRefused : i == 2 ? ErrorCategory.RequestRefused : ErrorCategory.UpstreamFault, completionResult.ErrorCategory);
                Assert.DoesNotContain("sk-proj", completionResult.ErrorMessage);
                Assert.DoesNotContain("WxYz", completionResult.ErrorMessage);
                if (i < 2)
                {
                    Assert.Contains("Create a new one.", completionResult.ErrorMessage);
                }
            }
        }

        /// <summary>
        /// Tests the answer limit of <see cref="Modify.CompleteAsync(HttpClient?, ProviderConfiguration?, JsonObject?, Func{HarnessEvent, CancellationToken, Task}?, System.Diagnostics.Stopwatch?, Action{Usage}?, CancellationToken)"/>: an endless text stream, one endless line and endless empty tool calls each end with <see cref="ErrorCategory.AnswerTooLong"/> instead of filling the memory, and an endless error body is cut; an answer of 32 000 small events passes.
        /// </summary>
        [Fact]
        public async Task CompleteAsync_AnswerLimit()
        {
            string text = new('a', 10000);
            string[] chunks =
            [
                $$$"""data: {"choices":[{"delta":{"content":"{{{text}}}"}}]}{{{"\n\n"}}}""",
                text,
            ];

            foreach (string chunk in chunks)
            {
                using EndlessStream endlessStream = new(index => chunk, 50000000);
                CompletionResult completionResult = await CompleteAsync_Endless(endlessStream);
                Assert.Equal(ErrorCategory.AnswerTooLong, completionResult.ErrorCategory);
                Assert.Null(completionResult.Message);
                Assert.False(endlessStream.Exhausted);
            }

            using EndlessStream endlessStream_ToolCalls = new(index => $$$"""data: {"choices":[{"delta":{"tool_calls":[{"index":{{{index}}}}]}}]}{{{"\n\n"}}}""", 500000);
            CompletionResult completionResult_ToolCalls = await CompleteAsync_Endless(endlessStream_ToolCalls);
            Assert.Equal(ErrorCategory.AnswerTooLong, completionResult_ToolCalls.ErrorCategory);
            Assert.False(endlessStream_ToolCalls.Exhausted);

            StubHttpMessageHandler stubHttpMessageHandler_Error = new();
            using EndlessStream endlessStream_Error = new(index => text, 50000000);
            stubHttpMessageHandler_Error.Enqueue((httpRequestMessage, cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StreamContent(endlessStream_Error) }));
            using HttpClient httpClient_Error = new(stubHttpMessageHandler_Error);
            CompletionResult completionResult_Error = await httpClient_Error.CompleteAsync(ProviderConfiguration_Local(), [], null, null);
            Assert.Equal(ErrorCategory.UpstreamFault, completionResult_Error.ErrorCategory);
            Assert.False(endlessStream_Error.Exhausted);

            // A real stream sends about one token per event, so its raw size is far above the size of the answer.
            string chunk_Small = $$$"""data: {"id":"{{{new string('i', 250)}}}","choices":[{"delta":{"content":"word "}}]}{{{"\n\n"}}}""";
            using EndlessStream endlessStream_Small = new(index => chunk_Small, 32000L * chunk_Small.Length);
            CompletionResult completionResult_Small = await CompleteAsync_Endless(endlessStream_Small);
            Assert.Equal(ErrorCategory.Undefined, completionResult_Small.ErrorCategory);
            Assert.Equal(32000 * 5, Assert.IsType<TextContent>(completionResult_Small.Message!.Contents![0]).Text!.Length);

            static async Task<CompletionResult> CompleteAsync_Endless(Stream stream)
            {
                StubHttpMessageHandler stubHttpMessageHandler = new();
                stubHttpMessageHandler.Enqueue((httpRequestMessage, cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }));
                using HttpClient httpClient = new(stubHttpMessageHandler);
                return await httpClient.CompleteAsync(ProviderConfiguration_Local(), [], null, null);
            }
        }
    }
}
