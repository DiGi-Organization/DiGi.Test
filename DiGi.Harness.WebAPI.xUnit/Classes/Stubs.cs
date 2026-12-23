using DiGi.Harness.Classes;
using DiGi.Harness.Interfaces;
using DiGi.Harness.WebAPI.Classes;
using DiGi.Harness.WebAPI.Interfaces;
using Microsoft.AspNetCore.Http;
using System.Net;
using System.Net.Http;
using System.Text;

namespace DiGi.Harness.WebAPI.xUnit
{
    /// <summary>
    /// An <see cref="IHarnessHost"/> returning a fixed user (or none), no tools and a fixed prompt.
    /// </summary>
    public sealed class StubHarnessHost : IHarnessHost
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="StubHarnessHost"/> class.
        /// </summary>
        /// <param name="harnessUser">The user every request resolves to, or null for a signed-out request.</param>
        public StubHarnessHost(HarnessUser? harnessUser)
        {
            HarnessUser = harnessUser;
        }

        /// <summary>
        /// Gets or sets the user every request resolves to, or null for a signed-out request.
        /// </summary>
        public HarnessUser? HarnessUser { get; set; }

        /// <summary>
        /// Returns <see cref="HarnessUser"/>.
        /// </summary>
        /// <param name="httpContext">The request.</param>
        /// <param name="cancellationToken">The token that cancels the lookup.</param>
        /// <returns>The user.</returns>
        public Task<HarnessUser?> UserAsync(HttpContext httpContext, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(HarnessUser);
        }

        /// <summary>
        /// Returns no tools.
        /// </summary>
        /// <param name="httpContext">The request.</param>
        /// <param name="harnessUser">The user.</param>
        /// <param name="cancellationToken">The token that cancels the setup.</param>
        /// <returns>An empty list.</returns>
        public Task<IReadOnlyList<ITool>> ToolsAsync(HttpContext httpContext, HarnessUser harnessUser, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ITool>>([]);
        }

        /// <summary>
        /// Returns a fixed prompt.
        /// </summary>
        /// <param name="cancellationToken">The token that cancels the build.</param>
        /// <returns>The prompt.</returns>
        public Task<string?> SystemPromptAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<string?>("Test prompt.");
        }
    }

    /// <summary>
    /// A host that also offers client tools (<see cref="IHarnessClientToolHost"/>): a fixed user, no server tools, and its own definitions of the client tools, returned for the names a page declares.
    /// </summary>
    public sealed class StubClientToolHost : IHarnessHost, IHarnessClientToolHost
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="StubClientToolHost"/> class.
        /// </summary>
        /// <param name="harnessUser">The user every request resolves to.</param>
        /// <param name="toolDefinitions">The host's own definitions of its client tools.</param>
        public StubClientToolHost(HarnessUser? harnessUser, IEnumerable<ToolDefinition> toolDefinitions)
        {
            HarnessUser = harnessUser;
            ToolDefinitions = [.. toolDefinitions];
        }

        /// <summary>
        /// Gets the user every request resolves to.
        /// </summary>
        public HarnessUser? HarnessUser { get; }

        /// <summary>
        /// Gets the host's own definitions of its client tools.
        /// </summary>
        public List<ToolDefinition> ToolDefinitions { get; }

        /// <summary>
        /// Gets the names the page declared with the last message.
        /// </summary>
        public List<string> Declared { get; } = [];

        /// <summary>
        /// Returns <see cref="HarnessUser"/>.
        /// </summary>
        /// <param name="httpContext">The request.</param>
        /// <param name="cancellationToken">The token that cancels the lookup.</param>
        /// <returns>The user.</returns>
        public Task<HarnessUser?> UserAsync(HttpContext httpContext, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(HarnessUser);
        }

        /// <summary>
        /// Returns no server tools.
        /// </summary>
        /// <param name="httpContext">The request.</param>
        /// <param name="harnessUser">The user.</param>
        /// <param name="cancellationToken">The token that cancels the setup.</param>
        /// <returns>An empty list.</returns>
        public Task<IReadOnlyList<ITool>> ToolsAsync(HttpContext httpContext, HarnessUser harnessUser, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ITool>>([]);
        }

        /// <summary>
        /// Returns a fixed prompt.
        /// </summary>
        /// <param name="cancellationToken">The token that cancels the build.</param>
        /// <returns>The prompt.</returns>
        public Task<string?> SystemPromptAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<string?>("Test prompt.");
        }

        /// <summary>
        /// Records the declared names and returns the host's definitions of them.
        /// </summary>
        /// <param name="httpContext">The request.</param>
        /// <param name="harnessUser">The user.</param>
        /// <param name="names">The declared names.</param>
        /// <param name="cancellationToken">The token that cancels the lookup.</param>
        /// <returns>The host's definitions of the declared names.</returns>
        public Task<IReadOnlyList<ToolDefinition>> ClientToolsAsync(HttpContext httpContext, HarnessUser harnessUser, IReadOnlyList<string> names, CancellationToken cancellationToken = default)
        {
            Declared.Clear();
            Declared.AddRange(names);
            return Task.FromResult<IReadOnlyList<ToolDefinition>>([.. ToolDefinitions.Where(x => x.Name is not null && names.Contains(x.Name))]);
        }
    }

    /// <summary>
    /// An <see cref="IHttpClientFactory"/> whose clients answer from a queue of scripted SSE bodies.
    /// </summary>
    public sealed class StubHttpClientFactory : IHttpClientFactory, IDisposable
    {
        private readonly StubHttpMessageHandler stubHttpMessageHandler = new();

        /// <summary>
        /// Disposes the scripted handler.
        /// </summary>
        public void Dispose()
        {
            stubHttpMessageHandler.Dispose();
        }

        /// <summary>
        /// Queues a 200 response with an event-stream body.
        /// </summary>
        /// <param name="body">The body.</param>
        public void Enqueue(string body)
        {
            stubHttpMessageHandler.Answers.Enqueue((HttpStatusCode.OK, body, "text/event-stream"));
        }

        /// <summary>
        /// Queues a failure answer of a model provider with the status it failed with, which is what the harness
        /// turns into an error category: 401 for <c>KeyRefused</c>, 402 for <c>LimitReached</c>, 429 for <c>TooManyRequests</c>, 500 and above for
        /// <c>UpstreamFault</c> (<c>Query.ErrorCategory</c>).
        /// </summary>
        /// <param name="httpStatusCode">The status the provider answers with.</param>
        /// <param name="body">The error body it answers with.</param>
        public void Enqueue(HttpStatusCode httpStatusCode, string body)
        {
            stubHttpMessageHandler.Answers.Enqueue((httpStatusCode, body, "application/json"));
        }

        /// <summary>
        /// Gets the number of requests sent.
        /// </summary>
        public int Count => stubHttpMessageHandler.Count;

        /// <summary>
        /// Gets the bodies of the requests sent, in order.
        /// </summary>
        public IReadOnlyList<string> Requests => stubHttpMessageHandler.Requests;

        /// <summary>
        /// Creates a client on the scripted handler.
        /// </summary>
        /// <param name="name">The client name (ignored).</param>
        /// <returns>The client.</returns>
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(stubHttpMessageHandler, false);
        }

        private sealed class StubHttpMessageHandler : HttpMessageHandler
        {
            public Queue<(HttpStatusCode StatusCode, string Body, string MediaType)> Answers { get; } = new();

            public int Count { get; private set; }

            public List<string> Requests { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Count++;
                Requests.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
                Assert.True(Answers.Count != 0, "Unexpected model request.");

                (HttpStatusCode httpStatusCode, string body, string mediaType) = Answers.Dequeue();
                return new HttpResponseMessage(httpStatusCode) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
            }
        }
    }
}
