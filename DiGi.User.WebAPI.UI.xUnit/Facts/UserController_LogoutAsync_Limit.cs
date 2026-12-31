using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="UserController.LogoutAsync()"/> answers 200 with the cookie deleted when the service does not answer the revocation, after <see cref="Constants.Session.LogoutTimeoutSeconds"/> rather than the timeout of the client.
        /// </summary>
        [MediumFact]
        public async Task UserController_LogoutAsync_Limit()
        {
            DefaultHttpContext defaultHttpContext = HttpContext_User("good-token");
            UserController userController = new(new SilentHttpClientFactory())
            {
                ControllerContext = new ControllerContext { HttpContext = defaultHttpContext }
            };

            Stopwatch stopwatch = Stopwatch.StartNew();
            Assert.IsType<OkResult>(await userController.LogoutAsync());

            Assert.InRange(stopwatch.Elapsed.TotalSeconds, Constants.Session.LogoutTimeoutSeconds - 0.5, Constants.Default.HttpClientTimeoutSeconds - 1);
            AssertDeleted(defaultHttpContext.Response);
        }

        /// <summary>
        /// A service that accepts a request and never answers it.
        /// </summary>
        private sealed class SilentHttpClientFactory : IHttpClientFactory
        {
            public HttpClient CreateClient(string name)
            {
                return new HttpClient(new SilentHandler()) { Timeout = TimeSpan.FromSeconds(Constants.Default.HttpClientTimeoutSeconds) };
            }

            private sealed class SilentHandler : HttpMessageHandler
            {
                protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }
            }
        }
    }
}
