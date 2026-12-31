using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests a settings page on this site (DiGi.WebAPI.UI#11) through the real MVC pipeline: with a session the user service refuses, a redirect that names the reason and deletes the cookie; when the service fails or cannot be reached, 503 with the cookie kept; with an accepted one, the page, marked as one that needs a session.
        /// </summary>
        [Fact]
        public async Task SettingsPages_Session()
        {
            HttpStatusCode? httpStatusCode = HttpStatusCode.Unauthorized;
            SessionStub sessionStub = new(() => httpStatusCode);

            await using WebApplication webApplication = await SessionWebApplicationAsync(sessionStub);
            using HttpClient httpClient = webApplication.GetTestClient();

            using HttpResponseMessage httpResponseMessage_None = await httpClient.GetAsync("/settings/nodes");
            Assert.Equal("/login?returnUrl=%2Fsettings%2Fnodes", httpResponseMessage_None.Headers.Location?.OriginalString);
            Assert.Empty(sessionStub.RequestUris);

            httpClient.DefaultRequestHeaders.Add("Cookie", $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=some-token");

            using HttpResponseMessage httpResponseMessage_Ended = await httpClient.GetAsync("/settings/nodes");
            Assert.Equal(HttpStatusCode.Redirect, httpResponseMessage_Ended.StatusCode);
            Assert.Equal("/login?returnUrl=%2Fsettings%2Fnodes&reason=ended", httpResponseMessage_Ended.Headers.Location?.OriginalString);
            Assert.True(httpResponseMessage_Ended.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values));
            Assert.Contains(values, x => x.StartsWith($"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=; expires=Thu, 01 Jan 1970", StringComparison.Ordinal));

            foreach (HttpStatusCode? httpStatusCode_Unavailable in new HttpStatusCode?[] { HttpStatusCode.InternalServerError, null })
            {
                httpStatusCode = httpStatusCode_Unavailable;
                using HttpResponseMessage httpResponseMessage_Unavailable = await httpClient.GetAsync("/settings/nodes");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, httpResponseMessage_Unavailable.StatusCode);
                Assert.False(httpResponseMessage_Unavailable.Headers.Contains("Set-Cookie"));
            }

            httpStatusCode = HttpStatusCode.OK;
            using HttpResponseMessage httpResponseMessage_Active = await httpClient.GetAsync("/settings/nodes");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Active.StatusCode);
            Assert.True(httpResponseMessage_Active.Headers.CacheControl?.NoStore);
            Assert.Contains("data-digi-session=\"required\"", await httpResponseMessage_Active.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            Assert.Equal(4, sessionStub.RequestUris.Count);
            Assert.All(sessionStub.RequestUris, x => Assert.Equal(DiGi.User.WebAPI.UI.Constants.Default.UserSessionUri, x));

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests that the pages of this site ask nothing about the session, also with a cookie: the header goes by the cookie, the page is not marked as one that needs a session, and it links the styles of the notice an ended session shows.
        /// </summary>
        [Fact]
        public async Task PublicPages_Session()
        {
            SessionStub sessionStub = new(() => HttpStatusCode.Unauthorized);

            await using WebApplication webApplication = await SessionWebApplicationAsync(sessionStub);
            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=some-token");

            foreach (string path in new[] { "/", "/about", "/view3d" })
            {
                string body = await httpClient.GetStringAsync(path);
                Assert.DoesNotContain("data-digi-session=\"required\"", body, StringComparison.Ordinal);
                Assert.Contains("/css/session.css", body, StringComparison.Ordinal);
                Assert.Matches("<a id=\"gis-user-login\"[^>]* hidden", body);
            }

            Assert.Empty(sessionStub.RequestUris);

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests the sign-in view of this site: it shows why the visitor is there for a known reason and nothing for an unknown one, and its header is signed out when the session the request still carries has just been refused.
        /// </summary>
        [Fact]
        public async Task Login_Notice()
        {
            SessionStub sessionStub = new(() => HttpStatusCode.Unauthorized);

            await using WebApplication webApplication = await SessionWebApplicationAsync(sessionStub);
            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=some-token");

            string body_Ended = await httpClient.GetStringAsync("/login?reason=ended");
            Assert.Contains("<p class=\"digi-session-reason\" role=\"status\">Your session has ended. Sign in to continue.</p>", body_Ended, StringComparison.Ordinal);
            Assert.DoesNotContain("digi-node-bell", body_Ended, StringComparison.Ordinal);

            Assert.Contains("You have been logged out.", await httpClient.GetStringAsync("/login?reason=signedout"), StringComparison.Ordinal);
            Assert.DoesNotContain("digi-session-reason", await httpClient.GetStringAsync("/login?reason=other"), StringComparison.Ordinal);

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Starts the pages of this site, with the settings tabs it offers, over a stand-in of the user service.
        /// </summary>
        /// <param name="sessionStub">The service every HTTP client of the site reaches.</param>
        /// <returns>The started application, to be disposed by the caller.</returns>
        private static async Task<WebApplication> SessionWebApplicationAsync(SessionStub sessionStub)
        {
            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await DiGi.User.WebAPI.UI.Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.Configure<UserWebAPIUIOptions>(userWebAPIUIOptions => userWebAPIUIOptions.SettingsTabs = [DiGi.User.WebAPI.UI.Constants.SettingsTab.Nodes]);
            webApplicationBuilder.Services.AddKeyedSingleton(DiGi.WebAPI.UI.Constants.Default.View3DGateKey, new SemaphoreSlim(1, 1));
            webApplicationBuilder.Services.ConfigureHttpClientDefaults(httpClientBuilder => httpClientBuilder.ConfigurePrimaryHttpMessageHandler(() => sessionStub));
            webApplicationBuilder.Services.AddControllersWithViews()
                .AddApplicationPart(typeof(DiGi.WebAPI.UI.Controllers.HomeController).Assembly)
                .AddApplicationPart(typeof(UserController).Assembly);

            WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            return webApplication;
        }

        /// <summary>
        /// A stand-in of the user service: answers every request with the current status, or not at all when there is none.
        /// </summary>
        private sealed class SessionStub : HttpMessageHandler
        {
            private readonly Func<HttpStatusCode?> httpStatusCode;

            /// <summary>
            /// Initializes a new instance of the <see cref="SessionStub"/> class.
            /// </summary>
            /// <param name="httpStatusCode">Gives the status of the next answer; null when the service is unreachable.</param>
            public SessionStub(Func<HttpStatusCode?> httpStatusCode)
            {
                this.httpStatusCode = httpStatusCode;
            }

            /// <summary>
            /// Gets the address of every request received, in order.
            /// </summary>
            public List<string?> RequestUris { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                this.RequestUris.Add(request.RequestUri?.ToString());
                return this.httpStatusCode() is HttpStatusCode httpStatusCode_Temp ? Task.FromResult(new HttpResponseMessage(httpStatusCode_Temp)) : throw new HttpRequestException("The service is unreachable.");
            }
        }
    }
}
