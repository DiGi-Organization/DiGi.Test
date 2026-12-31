using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a settings page is never rendered for a session the service does not accept (<see cref="Modify.RequireSessionAsync"/>), on every one of them through the real MVC pipeline: accepted, the page is marked as one that needs a session and is not stored by the browser; refused (401), the visitor is sent to the sign-in page with the address, its query and the reason, and the cookie is deleted; when the service fails or cannot be reached, 503 with the cookie kept and the header still signed in.
        /// </summary>
        [Fact]
        public async Task Modify_RequireSessionAsync()
        {
            HttpStatusCode? httpStatusCode = HttpStatusCode.OK;
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => httpStatusCode is HttpStatusCode httpStatusCode_Temp ? new HttpResponseMessage(httpStatusCode_Temp) : throw new HttpRequestException("No connection could be made"));

            await using WebApplication webApplication = await WebApplicationAsync(userServiceStub);
            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=some-token");

            foreach (string path in new[] { "/settings/account", "/settings/integrations", "/settings/nodes", "/settings/nodes?job=1", "/settings/nodes/pair?code=abc", "/settings/nodes/download" })
            {
                httpStatusCode = HttpStatusCode.OK;
                using HttpResponseMessage httpResponseMessage_Active = await httpClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Active.StatusCode);
                Assert.True(httpResponseMessage_Active.Headers.CacheControl?.NoStore);
                Assert.Null(SetCookie(httpResponseMessage_Active));

                httpStatusCode = HttpStatusCode.Unauthorized;
                using HttpResponseMessage httpResponseMessage_Ended = await httpClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.Redirect, httpResponseMessage_Ended.StatusCode);
                Assert.Equal($"/login?returnUrl={Uri.EscapeDataString(path)}&reason=ended", httpResponseMessage_Ended.Headers.Location?.ToString());
                Assert.True(httpResponseMessage_Ended.Headers.CacheControl?.NoStore);
                Assert.StartsWith($"{Constants.Default.UserTokenCookieName}=; expires=Thu, 01 Jan 1970", SetCookie(httpResponseMessage_Ended), StringComparison.Ordinal);

                foreach (HttpStatusCode? httpStatusCode_Unavailable in new HttpStatusCode?[] { HttpStatusCode.InternalServerError, HttpStatusCode.Forbidden, null })
                {
                    httpStatusCode = httpStatusCode_Unavailable;
                    using HttpResponseMessage httpResponseMessage_Unavailable = await httpClient.GetAsync(path);
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, httpResponseMessage_Unavailable.StatusCode);
                    Assert.Null(SetCookie(httpResponseMessage_Unavailable));

                    string body = await httpResponseMessage_Unavailable.Content.ReadAsStringAsync();
                    Assert.Contains("session-unavailable-title", body, StringComparison.Ordinal);
                    Assert.Contains($"href=\"{path}\"", body, StringComparison.Ordinal);
                    Assert.Contains("digi-node-bell", body, StringComparison.Ordinal);
                    Assert.DoesNotContain("data-digi-session", body, StringComparison.Ordinal);
                }
            }

            // Every shipped page is marked for user.js; the account view of this host is its own and is not.
            httpStatusCode = HttpStatusCode.OK;
            foreach (string path in new[] { "settings/integrations", "settings/nodes", "settings/nodes/download" })
            {
                string body = await httpClient.GetStringAsync(path);
                Assert.Contains("data-digi-session=\"required\"", body, StringComparison.Ordinal);
                Assert.Contains("/css/session.css", body, StringComparison.Ordinal);
            }

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests what the layout is told: a public page asks nothing and answers by the cookie; the sign-in page opened with a session the service refuses shows a signed-out header, although the request still carries the cookie.
        /// </summary>
        [Fact]
        public async Task Query_IsSignedIn()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.Unauthorized));

            await using WebApplication webApplication = await WebApplicationAsync(userServiceStub);
            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=some-token");

            Assert.Contains("digi-node-bell", await httpClient.GetStringAsync("bell-page"), StringComparison.Ordinal);
            Assert.Empty(userServiceStub.Requests);

            using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync("login?reason=ended");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            Assert.DoesNotContain("digi-node-bell", await httpResponseMessage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.StartsWith($"{Constants.Default.UserTokenCookieName}=;", SetCookie(httpResponseMessage), StringComparison.Ordinal);

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests the sign-in page (<see cref="UserController.LoginPageAsync"/>): the notice of each known <c>reason</c>, and none for another value, which does not appear in the page; a visitor who is signed in is sent on to a local address only, but gets the form when an action needs a recent sign-in; when the service cannot say, the form is shown and the cookie kept.
        /// </summary>
        [Fact]
        public async Task UserController_LoginPageAsync()
        {
            HttpStatusCode httpStatusCode = HttpStatusCode.OK;
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(httpStatusCode));

            await using WebApplication webApplication = await WebApplicationAsync(userServiceStub);
            using HttpClient httpClient = webApplication.GetTestClient();

            foreach ((string reason, string notice) in new[] { ("signedout", "You have been logged out."), ("ended", "Your session has ended. Sign in to continue."), ("fresh", "Sign in again to confirm that it is you."), ("injected-words", string.Empty), ("", string.Empty) })
            {
                string body = await httpClient.GetStringAsync($"login?reason={reason}");
                Assert.Contains($"<p id=\"test-notice\">{notice}</p>", body, StringComparison.Ordinal);
                Assert.DoesNotContain("injected-words", body, StringComparison.Ordinal);
            }

            Assert.Empty(userServiceStub.Requests);

            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=some-token");

            using HttpResponseMessage httpResponseMessage_Active = await httpClient.GetAsync("login?returnUrl=%2Fsettings%2Fnodes%3Fjob%3D1");
            Assert.Equal(HttpStatusCode.Redirect, httpResponseMessage_Active.StatusCode);
            Assert.Equal("/settings/nodes?job=1", httpResponseMessage_Active.Headers.Location?.ToString());

            using HttpResponseMessage httpResponseMessage_Foreign = await httpClient.GetAsync("login?returnUrl=https%3A%2F%2Fexample.org%2F");
            Assert.Equal("/", httpResponseMessage_Foreign.Headers.Location?.ToString());

            using HttpResponseMessage httpResponseMessage_Fresh = await httpClient.GetAsync("login?returnUrl=%2Fsettings%2Fnodes&reason=fresh");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Fresh.StatusCode);

            httpStatusCode = HttpStatusCode.InternalServerError;
            using HttpResponseMessage httpResponseMessage_Unavailable = await httpClient.GetAsync("login");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Unavailable.StatusCode);
            Assert.Null(SetCookie(httpResponseMessage_Unavailable));

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Starts a host of the library over the stub service, with the fixture views of this assembly.
        /// </summary>
        private static async Task<WebApplication> WebApplicationAsync(UserServiceStub userServiceStub)
        {
            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.AddControllersWithViews()
                .AddApplicationPart(Assembly.GetExecutingAssembly())
                .AddApplicationPart(typeof(UserController).Assembly);

            WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            return webApplication;
        }

        /// <summary>
        /// Gets the session cookie line a response writes, or null when it writes none.
        /// </summary>
        private static string? SetCookie(HttpResponseMessage httpResponseMessage)
        {
            return httpResponseMessage.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values) ? values.FirstOrDefault(x => x.StartsWith(Constants.Default.UserTokenCookieName + "=", StringComparison.Ordinal)) : null;
        }
    }
}
