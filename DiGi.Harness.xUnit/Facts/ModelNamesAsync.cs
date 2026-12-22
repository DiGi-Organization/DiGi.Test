using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using System.Net;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Query.ModelNamesAsync(HttpClient?, UserProvider?, string?, CancellationToken)"/> against an OpenAI-compatible service: the single GET {baseUri}/models carries the Bearer key, the answer keeps only the usable names in order ("a", "b") and drops the duplicate, the control-character name, the over-long name, the number and the object without an id, and answers <see cref="ErrorCategory.Undefined"/>.
        /// </summary>
        [Fact]
        public async Task ModelNamesAsync_OpenAI()
        {
            UserProvider userProvider = new("test", "Test", Protocol.OpenAI, "https://api.service.test/v1", null, 1000, false);
            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, $$$"""{"data":[{"id":"a"},{"id":"b"},{"id":"a"},{"id":"c\u0007"},{"id":"{{{new string('x', 201)}}}"},{"id":7},{}]}""", "application/json");
            using HttpClient httpClient = new(stubHttpMessageHandler, false);

            ModelNamesResult modelNamesResult = await httpClient.ModelNamesAsync(userProvider, "sk-test-123456789");

            Assert.Equal(ErrorCategory.Undefined, modelNamesResult.ErrorCategory);
            Assert.Equal(["a", "b"], modelNamesResult.ModelNames);
            Assert.Single(stubHttpMessageHandler.Requests);
            Assert.Equal(HttpMethod.Get, stubHttpMessageHandler.Requests[0].Method);
            Assert.Equal("https://api.service.test/v1/models", stubHttpMessageHandler.Requests[0].Uri?.ToString());
            Assert.Equal("Bearer sk-test-123456789", stubHttpMessageHandler.Requests[0].Authorization);
        }

        /// <summary>
        /// Tests <see cref="Query.ModelNamesAsync(HttpClient?, UserProvider?, string?, CancellationToken)"/> against an Anthropic service: the first request is GET {baseUri}/v1/models?limit=1000 with the x-api-key and anthropic-version headers, its body announces more pages ("has_more": true, "last_id": "m1"), so the second request follows with &amp;after_id=m1 and the names of both pages are answered in order.
        /// </summary>
        [Fact]
        public async Task ModelNamesAsync_Anthropic()
        {
            UserProvider userProvider = new("test", "Test", Protocol.Anthropic, "https://api.anthropic.test", null, 1000, false);
            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, """{"data":[{"id":"a1"},{"id":"a2"}],"has_more":true,"last_id":"m1"}""", "application/json");
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, """{"data":[{"id":"b1"},{"id":"b2"}]}""", "application/json");
            using HttpClient httpClient = new(stubHttpMessageHandler, false);

            ModelNamesResult modelNamesResult = await httpClient.ModelNamesAsync(userProvider, "sk-test-123456789");

            Assert.Equal(ErrorCategory.Undefined, modelNamesResult.ErrorCategory);
            Assert.Equal(["a1", "a2", "b1", "b2"], modelNamesResult.ModelNames);
            Assert.Equal(2, stubHttpMessageHandler.Requests.Count);
            Assert.Equal(HttpMethod.Get, stubHttpMessageHandler.Requests[0].Method);
            Assert.Equal("https://api.anthropic.test/v1/models?limit=1000", stubHttpMessageHandler.Requests[0].Uri?.ToString());
            Assert.Equal("sk-test-123456789", stubHttpMessageHandler.Headers[0]["x-api-key"]);
            Assert.Equal(Constants.Anthropic.Version, stubHttpMessageHandler.Headers[0]["anthropic-version"]);
            Assert.Equal(HttpMethod.Get, stubHttpMessageHandler.Requests[1].Method);
            Assert.Equal("https://api.anthropic.test/v1/models?limit=1000&after_id=m1", stubHttpMessageHandler.Requests[1].Uri?.ToString());
        }

        /// <summary>
        /// Tests the failures of <see cref="Query.ModelNamesAsync(HttpClient?, UserProvider?, string?, CancellationToken)"/> and of <see cref="Create.ProviderConfiguration(UserProvider?, string?, string?, string?)"/>: a 401 answers KeyRefused, a 200 "not json" answers UpstreamFault, a 3xx or a 500 answers UpstreamFault, an http base URI and a key with a line break are refused without any request, and the created provider keeps the service's protocol, address and settings while unusable input gives null.
        /// </summary>
        [Fact]
        public async Task ModelNamesAsync_Failures_ProviderConfiguration()
        {
            UserProvider userProvider = new("test", "Test", Protocol.OpenAI, "https://api.service.test/v1", null, 1000, false);
            UserProvider userProvider_Http = new("test", "Test", Protocol.OpenAI, "http://api.service.test/v1", null, 1000, false);

            StubHttpMessageHandler stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.Unauthorized, "{}", "application/json");
            using (HttpClient httpClient = new(stubHttpMessageHandler, false))
            {
                ModelNamesResult modelNamesResult = await httpClient.ModelNamesAsync(userProvider, "sk-test-123456789");
                Assert.Equal(ErrorCategory.KeyRefused, modelNamesResult.ErrorCategory);
                Assert.Single(stubHttpMessageHandler.Requests);
            }

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.OK, "not json", "application/json");
            using (HttpClient httpClient = new(stubHttpMessageHandler, false))
            {
                ModelNamesResult modelNamesResult = await httpClient.ModelNamesAsync(userProvider, "sk-test-123456789");
                Assert.Equal(ErrorCategory.UpstreamFault, modelNamesResult.ErrorCategory);
                Assert.Single(stubHttpMessageHandler.Requests);
            }

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.Redirect, "{}", "application/json");
            using (HttpClient httpClient = new(stubHttpMessageHandler, false))
            {
                ModelNamesResult modelNamesResult = await httpClient.ModelNamesAsync(userProvider, "sk-test-123456789");
                Assert.Equal(ErrorCategory.UpstreamFault, modelNamesResult.ErrorCategory);
            }

            stubHttpMessageHandler = new();
            stubHttpMessageHandler.Enqueue(HttpStatusCode.InternalServerError, "{}", "application/json");
            using (HttpClient httpClient = new(stubHttpMessageHandler, false))
            {
                ModelNamesResult modelNamesResult = await httpClient.ModelNamesAsync(userProvider, "sk-test-123456789");
                Assert.Equal(ErrorCategory.UpstreamFault, modelNamesResult.ErrorCategory);
            }

            stubHttpMessageHandler = new();
            using (HttpClient httpClient = new(stubHttpMessageHandler, false))
            {
                ModelNamesResult modelNamesResult = await httpClient.ModelNamesAsync(userProvider_Http, "sk-test-123456789");
                Assert.Equal(ErrorCategory.InvalidConfiguration, modelNamesResult.ErrorCategory);
                Assert.Empty(stubHttpMessageHandler.Requests);
            }

            stubHttpMessageHandler = new();
            using (HttpClient httpClient = new(stubHttpMessageHandler, false))
            {
                ModelNamesResult modelNamesResult = await httpClient.ModelNamesAsync(userProvider, "sk-test-123456789\r\nX-Other: 1");
                Assert.Equal(ErrorCategory.KeyRefused, modelNamesResult.ErrorCategory);
                Assert.Empty(stubHttpMessageHandler.Requests);
            }

            ProviderConfiguration? providerConfiguration = Create.ProviderConfiguration(userProvider, "own:1", "model-x", "sk-test-123456789");
            Assert.NotNull(providerConfiguration);
            Assert.Equal("own:1", providerConfiguration.Name);
            Assert.Equal("model-x", providerConfiguration.Model);
            Assert.Equal("sk-test-123456789", providerConfiguration.Key);
            Assert.Equal(userProvider.Protocol, providerConfiguration.Protocol);
            Assert.Equal(userProvider.BaseUri, providerConfiguration.BaseUri);
            Assert.Equal(userProvider.MaxTokens, providerConfiguration.MaxTokens);
            Assert.Equal(userProvider.ReplayReasoning, providerConfiguration.ReplayReasoning);
            Assert.True(providerConfiguration.Enabled);
            Assert.False(providerConfiguration.Thinking);
            Assert.False(providerConfiguration.AnthropicFallbacks);
            Assert.Null(providerConfiguration.Effort);
            Assert.True(Query.IsUsable(providerConfiguration));

            Assert.Null(Create.ProviderConfiguration(userProvider_Http, "own:1", "model-x", "sk-test-123456789"));
            Assert.Null(Create.ProviderConfiguration(userProvider, "own:1", "", "sk-test-123456789"));
            Assert.Null(Create.ProviderConfiguration(userProvider, "own:1", "model-x", ""));
            Assert.Null(Create.ProviderConfiguration(userProvider, "own:1", "model-x", "sk-test-123456789\r\n"));
            Assert.Null(Create.ProviderConfiguration(null, "own:1", "model-x", "sk-test-123456789"));
        }
    }
}