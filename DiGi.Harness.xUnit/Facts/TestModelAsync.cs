using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using DiGi.Harness.Interfaces;
using System.Net;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Modify.TestModelAsync(HttpClient, ProviderConfiguration, string, IEnumerable{ToolDefinition}, CancellationToken)"/>: a streamed tool call for the real tool gives <see cref="ModelTestOutcome.Works"/> and the request body carries the system prompt, the built-in tool and the real tool in one request; a streamed text answer gives <see cref="ModelTestOutcome.ChatOnly"/>; a call to an unknown tool gives <see cref="ModelTestOutcome.ChatOnly"/>.
        /// </summary>
        [Fact]
        public async Task TestModelAsync()
        {
            ProviderConfiguration providerConfiguration = new("own:1", "Service", Protocol.OpenAI, "https://api.service.test/v1", "model-x", "sk-test-123456789", null, 0, null, false, false, false, true);
            ToolDefinition toolDefinition = new("describe_endpoint", "Describes.", "{\"type\":\"object\",\"properties\":{}}");

            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, $$$"""data: {"choices":[{"index":0,"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"connection_test","arguments":"{}"}}]}}]}{{{"\n\n"}}}data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}{{{"\n\n"}}}data: [DONE]{{{"\n\n"}}}""");
            ModelTestResult modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.Works, modelTestResult.ModelTestOutcome);
            Assert.Single(stubHttpMessageHandler.Requests);
            Assert.Contains("You are a helpful assistant.", stubHttpMessageHandler.Requests[0].Body);
            Assert.Contains("connection_test", stubHttpMessageHandler.Requests[0].Body);
            Assert.Contains("describe_endpoint", stubHttpMessageHandler.Requests[0].Body);

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, $$$"""data: {"choices":[{"index":0,"delta":{"role":"assistant","content":"Hello"}}]}{{{"\n\n"}}}data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}{{{"\n\n"}}}data: [DONE]{{{"\n\n"}}}""");
            modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.ChatOnly, modelTestResult.ModelTestOutcome);
            Assert.Single(stubHttpMessageHandler.Requests);

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, $$$"""data: {"choices":[{"index":0,"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"other","arguments":"{}"}}]}}]}{{{"\n\n"}}}data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}{{{"\n\n"}}}data: [DONE]{{{"\n\n"}}}""");
            modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.ChatOnly, modelTestResult.ModelTestOutcome);
            Assert.Single(stubHttpMessageHandler.Requests);

            static async Task<ModelTestResult> TestAsync(StubHttpMessageHandler stubHttpMessageHandler, ProviderConfiguration? providerConfiguration, string systemPrompt, ToolDefinition toolDefinition)
            {
                using HttpClient httpClient = new(stubHttpMessageHandler, false);
                return await Modify.TestModelAsync(httpClient, providerConfiguration, systemPrompt, [toolDefinition]);
            }
        }

        /// <summary>
        /// Tests the failures of <see cref="Modify.TestModelAsync(HttpClient, ProviderConfiguration, string, IEnumerable{ToolDefinition}, CancellationToken)"/>: 401 gives <see cref="ModelTestOutcome.KeyRefused"/>, 429 gives <see cref="ModelTestOutcome.Undefined"/> with <see cref="ErrorCategory.LimitReached"/>, 400 with a context-length message gives <see cref="ModelTestOutcome.ContextTooSmall"/>, 500 gives <see cref="ModelTestOutcome.NoAnswer"/>, a 400 refusing the tools is followed by one more call without them giving <see cref="ModelTestOutcome.ChatOnly"/>, the key never appears in <see cref="ModelTestResult.ErrorMessage"/> even when the error body repeats it, and a null provider configuration gives <see cref="ModelTestOutcome.Undefined"/> with <see cref="ErrorCategory.InvalidConfiguration"/> without a request.
        /// </summary>
        [Fact]
        public async Task TestModelAsync_Failures()
        {
            ProviderConfiguration providerConfiguration = new("own:1", "Service", Protocol.OpenAI, "https://api.service.test/v1", "model-x", "sk-test-123456789", null, 0, null, false, false, false, true);
            ToolDefinition toolDefinition = new("describe_endpoint", "Describes.", "{\"type\":\"object\",\"properties\":{}}");

            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.Unauthorized, """{"error":{"message":"invalid key"}}""", "application/json");
            ModelTestResult modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.KeyRefused, modelTestResult.ModelTestOutcome);
            Assert.Single(stubHttpMessageHandler.Requests);

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.TooManyRequests, """{"error":{"message":"rate limit reached"}}""", "application/json");
            modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.Undefined, modelTestResult.ModelTestOutcome);
            Assert.Equal(ErrorCategory.TooManyRequests, modelTestResult.ErrorCategory);
            Assert.Single(stubHttpMessageHandler.Requests);

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.BadRequest, """{"error":{"message":"This model's maximum context length is 4096 tokens"}}""", "application/json");
            modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.ContextTooSmall, modelTestResult.ModelTestOutcome);
            Assert.Single(stubHttpMessageHandler.Requests);

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.InternalServerError, "boom", "text/plain");
            modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.NoAnswer, modelTestResult.ModelTestOutcome);
            Assert.Single(stubHttpMessageHandler.Requests);

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.BadRequest, """{"error":{"message":"model-x does not support tools"}}""", "application/json");
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, $$$"""data: {"choices":[{"index":0,"delta":{"role":"assistant","content":"Hello"}}]}{{{"\n\n"}}}data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}{{{"\n\n"}}}data: [DONE]{{{"\n\n"}}}""");
            modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.ChatOnly, modelTestResult.ModelTestOutcome);
            Assert.Equal(2, stubHttpMessageHandler.Requests.Count);
            Assert.DoesNotContain("connection_test", stubHttpMessageHandler.Requests[1].Body ?? string.Empty);

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.Unauthorized, """{"error":{"message":"invalid key sk-test-123456789"}}""", "application/json");
            modelTestResult = await TestAsync(stubHttpMessageHandler, providerConfiguration, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.KeyRefused, modelTestResult.ModelTestOutcome);
            Assert.DoesNotContain("sk-test-123456789", modelTestResult.ErrorMessage ?? string.Empty);

            stubHttpMessageHandler = new();
            modelTestResult = await TestAsync(stubHttpMessageHandler, null, "You are a helpful assistant.", toolDefinition);

            Assert.Equal(ModelTestOutcome.Undefined, modelTestResult.ModelTestOutcome);
            Assert.Equal(ErrorCategory.InvalidConfiguration, modelTestResult.ErrorCategory);
            Assert.Empty(stubHttpMessageHandler.Requests);

            static async Task<ModelTestResult> TestAsync(StubHttpMessageHandler stubHttpMessageHandler, ProviderConfiguration? providerConfiguration, string systemPrompt, ToolDefinition toolDefinition)
            {
                using HttpClient httpClient = new(stubHttpMessageHandler, false);
                return await Modify.TestModelAsync(httpClient, providerConfiguration, systemPrompt, [toolDefinition]);
            }
        }
    }
}