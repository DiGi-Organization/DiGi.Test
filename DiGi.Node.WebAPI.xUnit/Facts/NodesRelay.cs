using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System.Net;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the node relay of DiGi.User.WebAPI.UI (the <see cref="NodesController"/> at <c>user/nodes</c>) end to end against this host with its test database: the session cookie the page presents travels upstream as <c>Bearer</c> and is accepted, each collection read answers 200 with the service's JSON body passed through, the anonymous release read mirrors the service's 404 (nothing is published beside a test host), the download is the relay's own redirect to the installer, and no header of the browser reaches the service (DiGi-Organization/DiGi.User.WebAPI.UI#20, #4).
        /// <para>The relay's other halves are facts of DiGi.User.WebAPI.UI.xUnit against a stub service; this one proves the same controller against the real service, so a contract change on either side is caught here.</para>
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodesRelay_ReadsAnswer200WithTheSession()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            string token = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser())!;

            NodeServiceForwarder nodeServiceForwarder = new(nodeWebAPIHost);
            NodesController nodesController = new(new NodeServiceForwarderFactory(nodeServiceForwarder))
            {
                ControllerContext = new ControllerContext { HttpContext = HttpContext_SessionCookie(token) }
            };

            (string Route, Func<Task<IActionResult>> Read)[] reads =
            [
                ("GET user/nodes", () => nodesController.GetAsync()),
                ("GET user/nodes/jobs", () => nodesController.GetJobsAsync(null, null, null)),
                ("GET user/nodes/events/summary", () => nodesController.GetEventsSummaryAsync()),
                ("GET user/nodes/events", () => nodesController.GetEventsAsync(null, null, null, null, null, null)),
                ("GET user/nodes/notifications", () => nodesController.GetNotificationsAsync()),
                ("GET user/nodes/settings", () => nodesController.GetSettingsAsync()),
                ("GET user/nodes/packages", () => nodesController.GetPackagesAsync()),
            ];

            foreach ((string route, Func<Task<IActionResult>> read) in reads)
            {
                ContentResult contentResult = Assert.IsType<ContentResult>(await read());
                Assert.Equal("application/json", contentResult.ContentType);
                Assert.False(string.IsNullOrWhiteSpace(contentResult.Content), $"{route} passed no body through.");
                _ = JsonNode.Parse(contentResult.Content!);
            }

            // The anonymous release read reaches the service and mirrors its 404: nothing is published beside a test host.
            Assert.Equal(404, Assert.IsType<StatusCodeResult>(await nodesController.GetReleaseAsync()).StatusCode);

            // The download never asks the service: the relay redirects to the installer's address itself.
            RedirectResult redirectResult = Assert.IsType<RedirectResult>(await nodesController.GetDownloadAsync());
            Assert.Equal(DiGi.User.WebAPI.UI.Constants.Default.NodeDownloadUri, redirectResult.Url);

            // Every request the relay sent presented the cookie token as Bearer - the reads with it, the release
            // without it - and none carried a header of the browser: the upstream request is built by the relay alone.
            Assert.Equal(reads.Length + 1, nodeServiceForwarder.Requests.Count);
            for (int i = 0; i < nodeServiceForwarder.Requests.Count; i++)
            {
                (HttpMethod method, Uri? requestUri, string? authorization, List<string> headers) = nodeServiceForwarder.Requests[i];
                Assert.NotNull(requestUri);
                Assert.Equal(i == reads.Length ? null : "Bearer " + token, authorization);

                Assert.DoesNotContain(headers, x => x.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
                    || x.Equals("CF-Connecting-IP", StringComparison.OrdinalIgnoreCase)
                    || x.Equals("X-DiGi-Client-IP", StringComparison.OrdinalIgnoreCase)
                    || x.Equals("X-DiGi-Subject", StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>
        /// Tests the AI permission routes of the relay against the running service, with the bodies the page sends (DiGi-Organization/DiGi.User.WebAPI.UI#11): a request of a <c>node.run</c> token waits until the relay approves or denies it; the permissions card saves a mode, a table of choices and limits left to their defaults; a session older than an hour cannot loosen them; and the pause switch stops the token.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodesRelay_AiRequestsAndPermissions()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            (string token, Guid accessTokenId) = NodeRunTokenOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "RelayAiFact", "1.0.0", null, null, null, null);

            NodeServiceForwarder nodeServiceForwarder = new(nodeWebAPIHost);
            NodesController NodesController_Session(string session) => new(new NodeServiceForwarderFactory(nodeServiceForwarder))
            {
                ControllerContext = new ControllerContext { HttpContext = HttpContext_SessionCookie(session) }
            };

            string session_Fresh = SessionOf(nodeWebAPIHost, nodeUser);
            string session_Stale = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, null)!;

            async Task<NodeJob> RequestAsync()
            {
                using HttpResponseMessage httpResponseMessage = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
                return await ReadAsync<NodeJob>(httpResponseMessage, HttpStatusCode.Accepted);
            }

            static T Read<T>(IActionResult actionResult) where T : DiGi.Core.Interfaces.ISerializableObject
            {
                ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
                return Core.Convert.ToDiGi<T>(contentResult.Content!)![0];
            }

            NodeJob nodeJob_Approved = await RequestAsync();
            Assert.Equal(NodeJobStatus.AwaitingApproval, nodeJob_Approved.Status);
            Assert.Equal(NodeJobStatus.Queued, Read<NodeJob>(await NodesController_Session(session_Fresh).ApproveJobAsync(new UserNodeApprovalParameter() { Id = nodeJob_Approved.Id, Always = false })).Status);

            NodeJob nodeJob_Denied = await RequestAsync();
            NodeJob nodeJob_Answer = Read<NodeJob>(await NodesController_Session(session_Stale).DenyJobAsync(new UserNodeDenialParameter() { Id = nodeJob_Denied.Id }));
            Assert.Equal((NodeJobStatus.Canceled, NodeJobReason.ApprovalDenied), (nodeJob_Answer.Status, nodeJob_Answer.Reason));

            // The body of the card: the table of "Custom", no rules, and limits left to the server's defaults.
            string body = """{"Subject":2,"AccessTokenId":"TOKEN","Settings":{"Mode":4,"Choices":[{"Action":1,"Permission":3},{"Action":2,"Permission":3},{"Action":3,"Permission":2},{"Action":4,"Permission":3},{"Action":5,"Permission":2},{"Action":6,"Permission":1},{"Action":7,"Permission":1}],"Rules":null,"Limits":{"MaxActiveJobs":null,"MaxJobsPerHour":10,"MaxRunningWorkflows":null}},"CancelJobs":false}""".Replace("TOKEN", accessTokenId.ToString("D"), StringComparison.Ordinal);
            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<StatusCodeResult>(await NodesController_Session(session_Stale).SetAiPermissionsAsync(JsonNode.Parse(body)!.AsObject())).StatusCode);

            NodeAiPermissionsResult nodeAiPermissionsResult = Read<NodeAiPermissionsResult>(await NodesController_Session(session_Fresh).SetAiPermissionsAsync(JsonNode.Parse(body)!.AsObject()));
            NodeAiSubject nodeAiSubject = nodeAiPermissionsResult.Subjects!.Single(x => x.AccessTokenId == accessTokenId);
            Assert.Equal((NodePermissionMode.Custom, 10), (nodeAiSubject.Settings!.Mode, nodeAiSubject.Settings.Limits!.MaxJobsPerHour!.Value));
            // Allowed by the table now, so the request of the token is queued without a question.
            using HttpResponseMessage httpResponseMessage_Automatic = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Equal(NodeJobStatus.Queued, (await ReadAsync<NodeJob>(httpResponseMessage_Automatic)).Status);

            NodeAiPermissionsResult nodeAiPermissionsResult_Paused = Read<NodeAiPermissionsResult>(await NodesController_Session(session_Stale).PauseAiAsync(JsonNode.Parse("""{"Paused":true,"CancelJobs":false}""")!.AsObject()));
            Assert.True(nodeAiPermissionsResult_Paused.Paused);
            Assert.True(Read<NodeAiPermissionsResult>(await NodesController_Session(session_Fresh).GetAiPermissionsAsync()).Paused);
        }

        /// <summary>
        /// Creates a request context carrying the session cookie the relay reads its upstream token from.
        /// </summary>
        /// <param name="tokenString">The session token of the signed-in page.</param>
        /// <returns>The context a controller action answers.</returns>
        private static DefaultHttpContext HttpContext_SessionCookie(string tokenString)
        {
            DefaultHttpContext defaultHttpContext = new();
            defaultHttpContext.Request.Headers.Cookie = $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}={tokenString}";
            defaultHttpContext.Request.ContentType = "application/json";

            return defaultHttpContext;
        }

        /// <summary>
        /// Sends the relay's upstream requests to a running <see cref="NodeWebAPIHost"/>, rewriting only the address, and records the method, URI, credential and header names of each one.
        /// </summary>
        private sealed class NodeServiceForwarder : HttpMessageHandler
        {
            private readonly NodeWebAPIHost nodeWebAPIHost;

            /// <summary>
            /// Initializes a new instance of the <see cref="NodeServiceForwarder"/> class.
            /// </summary>
            /// <param name="nodeWebAPIHost">The host every request is sent to.</param>
            public NodeServiceForwarder(NodeWebAPIHost nodeWebAPIHost)
            {
                this.nodeWebAPIHost = nodeWebAPIHost;
            }

            /// <summary>
            /// Gets every request received, in order: method, URI, <c>Authorization</c> header and header names.
            /// </summary>
            public List<(HttpMethod Method, Uri? RequestUri, string? Authorization, List<string> Headers)> Requests { get; } = [];

            /// <summary>
            /// Forwards the request to the host with its path and query, the credential and the body; the address of the relay's constants is the only thing replaced.
            /// </summary>
            /// <param name="request">The request the relay built.</param>
            /// <param name="cancellationToken">The token that cancels the request.</param>
            /// <returns>The answer of the host.</returns>
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                List<string> headers = [.. request.Headers.Select(x => x.Key)];
                if (request.Content is not null)
                {
                    headers.AddRange(request.Content.Headers.Select(x => x.Key));
                }

                Requests.Add((request.Method, request.RequestUri, request.Headers.Authorization?.ToString(), headers));

                Uri uri = new(nodeWebAPIHost.HttpClient.BaseAddress!, request.RequestUri!.PathAndQuery);
                using HttpRequestMessage httpRequestMessage_Forwarded = new(request.Method, uri);
                if (request.Headers.Authorization is not null)
                {
                    httpRequestMessage_Forwarded.Headers.Authorization = request.Headers.Authorization;
                }

                if (request.Content is not null)
                {
                    string body = await request.Content.ReadAsStringAsync(cancellationToken);
                    httpRequestMessage_Forwarded.Content = new StringContent(body, Encoding.UTF8, request.Content.Headers.ContentType?.MediaType ?? "application/json");
                }

                return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Forwarded, cancellationToken);
            }
        }

        /// <summary>
        /// An <see cref="IHttpClientFactory"/> handing out clients over one <see cref="NodeServiceForwarder"/>.
        /// </summary>
        private sealed class NodeServiceForwarderFactory : IHttpClientFactory
        {
            private readonly NodeServiceForwarder nodeServiceForwarder;

            /// <summary>
            /// Initializes a new instance of the <see cref="NodeServiceForwarderFactory"/> class.
            /// </summary>
            /// <param name="nodeServiceForwarder">The handler every created client sends through.</param>
            public NodeServiceForwarderFactory(NodeServiceForwarder nodeServiceForwarder)
            {
                this.nodeServiceForwarder = nodeServiceForwarder;
            }

            /// <summary>
            /// Creates a client that sends through the forwarder.
            /// </summary>
            /// <param name="name">The name the relay asks for.</param>
            /// <returns>The client.</returns>
            public HttpClient CreateClient(string name)
            {
                return new HttpClient(nodeServiceForwarder, disposeHandler: false);
            }
        }
    }
}
