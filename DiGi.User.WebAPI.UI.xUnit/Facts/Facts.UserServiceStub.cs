using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A stand-in for the user authentication service (DiGi.User.WebAPI): answers every request through a script and records what it was sent.
        /// <para>A script that throws reproduces a service that cannot be reached (<see cref="HttpRequestException"/>) or times out (<see cref="TaskCanceledException"/>).</para>
        /// </summary>
        private sealed class UserServiceStub : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, string?, HttpResponseMessage> respond;

            /// <summary>
            /// Initializes a new instance of the <see cref="UserServiceStub"/> class.
            /// </summary>
            /// <param name="respond">The script: answers a request, given the request and its body as text.</param>
            public UserServiceStub(Func<HttpRequestMessage, string?, HttpResponseMessage> respond)
            {
                this.respond = respond;
            }

            /// <summary>
            /// Gets every request received, in order: method, URI, <c>Authorization</c> header and body as text.
            /// </summary>
            public List<(HttpMethod Method, Uri? RequestUri, string? Authorization, string? Body)> Requests { get; } = [];

            /// <summary>
            /// Gets the <c>X-DiGi-Client-IP</c> of every request received, in order; null for a request without one.
            /// </summary>
            public List<string?> ClientAddresses { get; } = [];

            /// <summary>
            /// Gets the <c>CF-Connecting-IP</c> of every request received, in order; null for a request without one. The relay must never send it: Cloudflare refuses such a request (DiGi-Organization/DiGi.User.WebAPI.UI#18).
            /// </summary>
            public List<string?> CloudflareAddresses { get; } = [];

            /// <summary>
            /// Gets every header of every request received, in order - request and content headers together, as <c>Name: value</c> lines - so a fact can prove that no header of the browser reaches the upstream request (DiGi-Organization/DiGi.User.WebAPI.UI#4).
            /// </summary>
            public List<List<string>> Headers { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                Requests.Add((request.Method, request.RequestUri, request.Headers.Authorization?.ToString(), body));
                ClientAddresses.Add(request.Headers.TryGetValues("X-DiGi-Client-IP", out IEnumerable<string>? values) ? string.Join(", ", values) : null);
                CloudflareAddresses.Add(request.Headers.TryGetValues("CF-Connecting-IP", out IEnumerable<string>? values_Cloudflare) ? string.Join(", ", values_Cloudflare) : null);

                List<string> headerLines = [];
                foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
                {
                    foreach (string value in header.Value)
                    {
                        headerLines.Add(header.Key + ": " + value);
                    }
                }

                if (request.Content is not null)
                {
                    foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
                    {
                        foreach (string value in header.Value)
                        {
                            headerLines.Add(header.Key + ": " + value);
                        }
                    }
                }

                Headers.Add(headerLines);

                return respond(request, body);
            }
        }

        /// <summary>
        /// An <see cref="IHttpClientFactory"/> handing out clients over one <see cref="UserServiceStub"/>, and recording the client names asked for.
        /// </summary>
        private sealed class UserServiceStubHttpClientFactory : IHttpClientFactory
        {
            private readonly UserServiceStub userServiceStub;

            /// <summary>
            /// Initializes a new instance of the <see cref="UserServiceStubHttpClientFactory"/> class.
            /// </summary>
            /// <param name="userServiceStub">The handler every created client sends through.</param>
            public UserServiceStubHttpClientFactory(UserServiceStub userServiceStub)
            {
                this.userServiceStub = userServiceStub;
            }

            /// <summary>
            /// Gets the name of every client created, in order.
            /// </summary>
            public List<string> Names { get; } = [];

            public HttpClient CreateClient(string name)
            {
                Names.Add(name);
                return new HttpClient(userServiceStub, disposeHandler: false);
            }
        }

        /// <summary>
        /// Creates a JSON response of the stub service.
        /// </summary>
        private static HttpResponseMessage UserServiceJson(HttpStatusCode httpStatusCode, string json)
        {
            return new HttpResponseMessage(httpStatusCode) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        /// <summary>
        /// Creates a request context, with the session cookie when <paramref name="tokenString"/> is given and the JSON content type a page's POST sends.
        /// </summary>
        private static DefaultHttpContext HttpContext_User(string? tokenString)
        {
            DefaultHttpContext defaultHttpContext = new();
            if (tokenString is not null)
            {
                defaultHttpContext.Request.Headers.Cookie = $"{Constants.Default.UserTokenCookieName}={tokenString}";
            }

            defaultHttpContext.Request.ContentType = "application/json";

            return defaultHttpContext;
        }

        /// <summary>
        /// Creates a <see cref="UserController"/> over the stub service, answering the given request.
        /// </summary>
        private static UserController UserController_Stub(UserServiceStub userServiceStub, DefaultHttpContext defaultHttpContext)
        {
            return new UserController(new UserServiceStubHttpClientFactory(userServiceStub))
            {
                ControllerContext = new ControllerContext { HttpContext = defaultHttpContext }
            };
        }

        /// <summary>
        /// Creates a <see cref="NodesController"/> over the stub service, answering the given request.
        /// </summary>
        private static NodesController NodesController_Stub(UserServiceStub userServiceStub, DefaultHttpContext defaultHttpContext)
        {
            return new NodesController(new UserServiceStubHttpClientFactory(userServiceStub))
            {
                ControllerContext = new ControllerContext { HttpContext = defaultHttpContext }
            };
        }

        /// <summary>
        /// Gets the session cookie line of the response's <c>Set-Cookie</c> headers, or null when the response writes none.
        /// </summary>
        private static string? SetCookie_UserToken(HttpResponse httpResponse)
        {
            StringValues stringValues = httpResponse.Headers.SetCookie;

            return stringValues.FirstOrDefault(x => x is not null && x.StartsWith(Constants.Default.UserTokenCookieName + "=", StringComparison.Ordinal));
        }
    }
}
