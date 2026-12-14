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
    /// A host that also accepts client tools (<see cref="IHarnessClientToolHost"/>): a fixed user, no server tools, and the declared client tools whose names are on an allowlist (all of them when it is null).
    /// </summary>
    public sealed class StubClientToolHost : IHarnessHost, IHarnessClientToolHost
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="StubClientToolHost"/> class.
        /// </summary>
        /// <param name="harnessUser">The user every request resolves to.</param>
        /// <param name="names">The accepted client tool names, or null to accept every declared tool.</param>
        public StubClientToolHost(HarnessUser? harnessUser, IEnumerable<string>? names = null)
        {
            HarnessUser = harnessUser;
            Names = names is null ? null : [.. names];
        }

        /// <summary>
        /// Gets the user every request resolves to.
        /// </summary>
        public HarnessUser? HarnessUser { get; }

        /// <summary>
        /// Gets the accepted client tool names, or null to accept every declared tool.
        /// </summary>
        public HashSet<string>? Names { get; }

        /// <summary>
        /// Gets the definitions the host was offered by the last message.
        /// </summary>
        public List<ToolDefinition> Declared { get; } = [];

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
        /// Records the declared tools and returns those on <see cref="Names"/>.
        /// </summary>
        /// <param name="httpContext">The request.</param>
        /// <param name="harnessUser">The user.</param>
        /// <param name="toolDefinitions">The declared tools.</param>
        /// <param name="cancellationToken">The token that cancels the choice.</param>
        /// <returns>The accepted tools.</returns>
        public Task<IReadOnlyList<ToolDefinition>> ClientToolsAsync(HttpContext httpContext, HarnessUser harnessUser, IReadOnlyList<ToolDefinition> toolDefinitions, CancellationToken cancellationToken = default)
        {
            Declared.Clear();
            Declared.AddRange(toolDefinitions);
            return Task.FromResult<IReadOnlyList<ToolDefinition>>([.. toolDefinitions.Where(x => Names is null || (x.Name is not null && Names.Contains(x.Name)))]);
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
            stubHttpMessageHandler.Bodies.Enqueue(body);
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
            public Queue<string> Bodies { get; } = new();

            public int Count { get; private set; }

            public List<string> Requests { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Count++;
                Requests.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
                Assert.True(Bodies.Count != 0, "Unexpected model request.");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Bodies.Dequeue(), Encoding.UTF8, "text/event-stream") };
            }
        }
    }
}
