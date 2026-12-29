using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using System.Net;
using System.Text.Json.Nodes;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a model request which does not come to its end is still counted: an answer the user stops with the input the service reported and the output estimated from the text so far, a request stopped before any answer with its input estimated from the body, an answer that breaks off with both, and a request the service refuses not at all.
        /// </summary>
        [Fact]
        public async Task RunTurnAsync_UnfinishedUsage()
        {
            string start = "data: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":70,\"output_tokens\":1}}}\n\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}\n\n";
            string delta = "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"" + new string('a', 40) + "\"}}\n\n";

            // Stopped while the answer streams.
            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, start + delta + delta + delta);
            using CancellationTokenSource cancellationTokenSource = new();
            (List<Usage> usages, bool cancelled) = await RunAsync(stubHttpMessageHandler, ProviderConfiguration_Anthropic(), harnessEvent =>
            {
                if (harnessEvent is TextDeltaEvent)
                {
                    cancellationTokenSource.Cancel();
                }
            }, cancellationTokenSource.Token);
            Assert.True(cancelled);
            Usage usage = Assert.Single(usages);
            Assert.Equal(70, usage.InputTokens);
            Assert.InRange(usage.OutputTokens, 10, 30);

            // Stopped before the service answers.
            using CancellationTokenSource cancellationTokenSource_Early = new();
            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(async (httpRequestMessage, cancellationToken) =>
            {
                await cancellationTokenSource_Early.CancelAsync();
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            (usages, cancelled) = await RunAsync(stubHttpMessageHandler, ProviderConfiguration_Local(), null, cancellationTokenSource_Early.Token);
            Assert.True(cancelled);
            usage = Assert.Single(usages);
            Assert.InRange(usage.InputTokens, 100, 300);
            Assert.Equal(0, usage.OutputTokens);

            // The answer breaks off.
            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue((httpRequestMessage, cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream("data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"" + new string('a', 40) + "\"}}]}\n\n")) }));
            (usages, cancelled) = await RunAsync(stubHttpMessageHandler, ProviderConfiguration_Local(), null, CancellationToken.None);
            Assert.False(cancelled);
            usage = Assert.Single(usages);
            Assert.InRange(usage.InputTokens, 100, 300);
            Assert.Equal(10, usage.OutputTokens);

            // A refused request costs nothing.
            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.Unauthorized, "{}", "application/json");
            (usages, cancelled) = await RunAsync(stubHttpMessageHandler, ProviderConfiguration_Local(), null, CancellationToken.None);
            Assert.False(cancelled);
            Assert.Empty(usages);

            static async Task<(List<Usage> Usages, bool Cancelled)> RunAsync(StubHttpMessageHandler stubHttpMessageHandler, ProviderConfiguration providerConfiguration, Action<HarnessEvent>? action, CancellationToken cancellationToken)
            {
                using HttpClient httpClient = new(stubHttpMessageHandler, false);
                Classes.Conversation conversation = new(providerConfiguration.Name, [new Message(Role.User, [new TextContent(new string('b', 400))])]);
                List<Usage> result = [];
                try
                {
                    await conversation.RunTurnAsync(httpClient, providerConfiguration, null, null, (harnessEvent, cancellationToken_Event) => { action?.Invoke(harnessEvent); return Task.CompletedTask; }, (usage, cancellationToken_Usage) =>
                    {
                        Assert.False(cancellationToken_Usage.IsCancellationRequested);
                        result.Add(usage);
                        return Task.FromResult<string?>(null);
                    }, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return (result, true);
                }

                return (result, false);
            }
        }

        /// <summary>
        /// Tests the name the output limit is sent under: <c>max_tokens</c>, or <c>max_completion_tokens</c> for a service that asks for it, never both; the setting passes from the service to the provider of a turn and survives copying and JSON.
        /// </summary>
        [Fact]
        public void ProviderConfiguration_SendMaxCompletionTokens()
        {
            foreach (bool sendMaxCompletionTokens in new[] { false, true })
            {
                UserProvider userProvider = new("openai", "OpenAI", Protocol.OpenAI, "https://api.service.test/v1", null, 1000, false, sendMaxCompletionTokens);
                ProviderConfiguration? providerConfiguration = Create.ProviderConfiguration(userProvider, "own:1", "model-x", "sk-test-123456789");
                Assert.NotNull(providerConfiguration);
                Assert.Equal(sendMaxCompletionTokens, new ProviderConfiguration(providerConfiguration).SendMaxCompletionTokens);
                Core.xUnit.Query.SerializationCheck(providerConfiguration);

                JsonObject? jsonObject = new Classes.Conversation("own:1", [new Message(Role.User, [new TextContent("Hi")])]).ToOpenAI_JsonObject(providerConfiguration, null, null);
                Assert.NotNull(jsonObject);
                Assert.Equal(1000, jsonObject[sendMaxCompletionTokens ? "max_completion_tokens" : "max_tokens"]?.GetValue<int>());
                Assert.False(jsonObject.ContainsKey(sendMaxCompletionTokens ? "max_tokens" : "max_completion_tokens"));
            }
        }
    }
}
