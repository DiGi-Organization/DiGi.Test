using DiGi.Node.Classes;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a refused connection, a broken body and a timeout are answers of status 0, not exceptions.
        /// </summary>
        [Fact]
        public async Task NodeWebAPIClient_NetworkFailureIsStatusZero()
        {
            StubNodeHandler[] stubNodeHandlers =
            [
                new((httpRequestMessage, route) => throw new HttpRequestException("Refused.")),
                new((httpRequestMessage, route) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) }),
                new(async (httpRequestMessage, route, cancellationToken) =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                })
            ];

            foreach (StubNodeHandler stubNodeHandler in stubNodeHandlers)
            {
                NodeWebAPIResult<NodeIdResult> nodeWebAPIResult = await ClientOf(stubNodeHandler, TimeSpan.FromMilliseconds(200)).ConfirmKeyRotationAsync("token");

                Assert.Equal(0, nodeWebAPIResult.StatusCode);
                Assert.True(nodeWebAPIResult.IsNetworkFailure);
                Assert.False(nodeWebAPIResult.IsSuccess);
                Assert.False(string.IsNullOrWhiteSpace(nodeWebAPIResult.Message));
            }
        }

        /// <summary>
        /// Verifies that a requested cancellation is thrown, before the request without sending it and during it.
        /// </summary>
        [Fact]
        public async Task NodeWebAPIClient_CancellationIsThrown()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            StubNodeHandler stubNodeHandler = new(async (httpRequestMessage, route, cancellationToken) =>
            {
                cancellationTokenSource.Cancel();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            NodeWebAPIClient nodeWebAPIClient = ClientOf(stubNodeHandler);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nodeWebAPIClient.ConfirmKeyRotationAsync("token", cancellationTokenSource.Token));
            Assert.Single(stubNodeHandler.Routes);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nodeWebAPIClient.ConfirmKeyRotationAsync("token", cancellationTokenSource.Token));
            Assert.Single(stubNodeHandler.Routes);
        }

        /// <summary>
        /// Verifies that every call posts JSON to its route with the version of the tray, and with the session only where one is given.
        /// </summary>
        [Fact]
        public async Task NodeWebAPIClient_SendsVersionAndAuthorization()
        {
            List<string> requests = [];
            StubNodeHandler stubNodeHandler = new((httpRequestMessage, route) =>
            {
                string version = httpRequestMessage.Headers.TryGetValues(DiGi.Node.Constants.HeaderName.Version, out IEnumerable<string>? values) ? string.Join(",", values) : "-";
                requests.Add($"{httpRequestMessage.Method} {route} {httpRequestMessage.Content!.Headers.ContentType!.MediaType} {version} {httpRequestMessage.Headers.Authorization?.ToString() ?? "-"}");
                return JsonAnswer(200, new NodeIdResult(Guid.NewGuid()));
            });
            NodeWebAPIClient nodeWebAPIClient = ClientOf(stubNodeHandler);

            await nodeWebAPIClient.StartPairingAsync(null);
            await nodeWebAPIClient.PairingTokenAsync(null);
            await nodeWebAPIClient.SessionChallengeAsync(null);
            await nodeWebAPIClient.SessionAsync(null);
            await nodeWebAPIClient.RotateKeyAsync(null, "current");
            await nodeWebAPIClient.ConfirmKeyRotationAsync("pending");

            HttpClient httpClient = new(stubNodeHandler) { BaseAddress = new Uri("http://localhost/") };
            await new NodeWebAPIClient(httpClient, null).ConfirmKeyRotationAsync(" ");

            Assert.Equal(
            [
                "POST node/pairings application/json 0.1.0 -",
                "POST node/pairings/token application/json 0.1.0 -",
                "POST node/session/challenge application/json 0.1.0 -",
                "POST node/session application/json 0.1.0 -",
                "POST node/key/rotate application/json 0.1.0 Bearer current",
                "POST node/key/rotate/confirm application/json 0.1.0 Bearer pending",
                "POST node/key/rotate/confirm application/json - -"
            ], requests);
        }

        /// <summary>
        /// Verifies what is read from a refusal: the code and text, Retry-After as seconds or as a date measured from the date of the answer (never negative), and the minimum version of a 426.
        /// </summary>
        [Fact]
        public async Task NodeWebAPIClient_ReadsRefusals()
        {
            DateTimeOffset date = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            Func<HttpResponseMessage>? func = null;
            NodeWebAPIClient nodeWebAPIClient = ClientOf(new StubNodeHandler((httpRequestMessage, route) => func!()));

            func = () => JsonAnswer(429, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.RateLimited, "Too many."), TimeSpan.FromSeconds(7));
            NodeWebAPIResult<NodeIdResult> nodeWebAPIResult = await nodeWebAPIClient.ConfirmKeyRotationAsync("token");
            Assert.Equal((429, DiGi.Node.Constants.NodeErrorCode.RateLimited, "Too many."), (nodeWebAPIResult.StatusCode, nodeWebAPIResult.Code, nodeWebAPIResult.Message));
            Assert.Equal(TimeSpan.FromSeconds(7), nodeWebAPIResult.RetryAfter);
            Assert.Null(nodeWebAPIResult.Value);
            Assert.Null(nodeWebAPIResult.MinimumVersion);

            foreach ((int seconds, int expected) in new[] { (90, 90), (-90, 0) })
            {
                func = () =>
                {
                    HttpResponseMessage httpResponseMessage = JsonAnswer(503, new NodeErrorResult(null, null));
                    httpResponseMessage.Headers.Date = date;
                    httpResponseMessage.Headers.RetryAfter = new(date.AddSeconds(seconds));
                    return httpResponseMessage;
                };
                Assert.Equal(TimeSpan.FromSeconds(expected), (await nodeWebAPIClient.ConfirmKeyRotationAsync("token")).RetryAfter);
            }

            func = () => JsonAnswer(426, new NodeUpdateRequiredResult(DiGi.Node.Constants.NodeErrorCode.UpdateRequired, "Update.", "2.3.4"));
            nodeWebAPIResult = await nodeWebAPIClient.ConfirmKeyRotationAsync("token");
            Assert.Equal((426, "2.3.4", "Update."), (nodeWebAPIResult.StatusCode, nodeWebAPIResult.MinimumVersion, nodeWebAPIResult.Message));
            Assert.Null(nodeWebAPIResult.RetryAfter);

            // The page of a captive portal, and JSON that is not an object.
            foreach (string text in new[] { "<html>Sign in</html>", "[1]", "" })
            {
                func = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) };
                nodeWebAPIResult = await nodeWebAPIClient.ConfirmKeyRotationAsync("token");
                Assert.Equal(200, nodeWebAPIResult.StatusCode);
                Assert.False(nodeWebAPIResult.IsSuccess);
            }
        }

        /// <summary>
        /// Verifies that an answer of 64 KiB is read and one byte more is refused.
        /// </summary>
        [Fact]
        public async Task NodeWebAPIClient_OversizedAnswerIsRefused()
        {
            Guid guid = Guid.NewGuid();
            string text = Core.Convert.ToSystem_String(new NodeIdResult(guid))!.Trim();
            text = text.StartsWith('[') ? text[1..^1].Trim() : text;

            foreach ((int length, bool expected) in new[] { (64 * 1024, true), ((64 * 1024) + 1, false) })
            {
                string body = text + new string(' ', length - Encoding.UTF8.GetByteCount(text));
                NodeWebAPIClient nodeWebAPIClient = ClientOf(new StubNodeHandler((httpRequestMessage, route) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }));

                NodeWebAPIResult<NodeIdResult> nodeWebAPIResult = await nodeWebAPIClient.ConfirmKeyRotationAsync("token");

                Assert.Equal(200, nodeWebAPIResult.StatusCode);
                Assert.Equal(expected, nodeWebAPIResult.IsSuccess);
                Assert.Equal(expected ? guid : null, nodeWebAPIResult.Value?.NodeId);
            }
        }

        private sealed class BrokenStream : MemoryStream
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                throw new IOException("The connection was reset.");
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                throw new IOException("The connection was reset.");
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                throw new IOException("The connection was reset.");
            }
        }
    }
}
