using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the four pages of this site that need a session (DiGi.GIS.WebAPI.UI#109) through the real MVC pipeline: without a cookie, a redirect to the sign-in page and no session call; with a session the user service refuses, a redirect that names the reason and deletes the cookie; when the service fails or cannot be reached, 503 with the cookie kept; with an accepted one, the page, marked as one that needs a session and not stored by the browser. The query of the address survives the redirect.
        /// </summary>
        [Fact]
        public async Task PrivatePages_Session()
        {
            HttpStatusCode? httpStatusCode = HttpStatusCode.OK;
            ScriptedWebApi scriptedWebApi = new((request, body) => httpStatusCode is HttpStatusCode httpStatusCode_Temp ? new HttpResponseMessage(httpStatusCode_Temp) : throw new HttpRequestException("The service is unreachable."));

            await using WebApplication webApplication = await SessionWebApplicationAsync(scriptedWebApi);
            using HttpClient httpClient = webApplication.GetTestClient();

            string[] paths = ["/ortodata", "/ortodata?countyid=1465&reference=PL.1%2F2", "/ortodata?mode=area&x_1=1&y_1=2&x_2=3&y_2=4", "/buildingshape", "/nodes/map?id=aaaaaaaa-1111-4111-8111-111111111111", "/assistant"];

            foreach (string path in paths)
            {
                using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.Redirect, httpResponseMessage.StatusCode);
                Assert.Equal($"/login?returnUrl={Uri.EscapeDataString(path)}", httpResponseMessage.Headers.Location?.OriginalString);
            }

            // Without a workflow the results map is a bad request, whoever asks.
            Assert.Equal(HttpStatusCode.BadRequest, (await httpClient.GetAsync("/nodes/map")).StatusCode);
            Assert.Empty(scriptedWebApi.Requests);

            httpClient.DefaultRequestHeaders.Add("Cookie", $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=some-token");
            Assert.Equal(HttpStatusCode.BadRequest, (await httpClient.GetAsync("/nodes/map")).StatusCode);
            Assert.Empty(scriptedWebApi.Requests);

            foreach (string path in paths)
            {
                httpStatusCode = HttpStatusCode.Unauthorized;
                using HttpResponseMessage httpResponseMessage_Ended = await httpClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.Redirect, httpResponseMessage_Ended.StatusCode);
                Assert.Equal($"/login?returnUrl={Uri.EscapeDataString(path)}&reason=ended", httpResponseMessage_Ended.Headers.Location?.OriginalString);
                Assert.True(IsSessionCookieDeleted(httpResponseMessage_Ended));

                foreach (HttpStatusCode? httpStatusCode_Unavailable in new HttpStatusCode?[] { HttpStatusCode.InternalServerError, null })
                {
                    httpStatusCode = httpStatusCode_Unavailable;
                    using HttpResponseMessage httpResponseMessage_Unavailable = await httpClient.GetAsync(path);
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, httpResponseMessage_Unavailable.StatusCode);
                    Assert.False(httpResponseMessage_Unavailable.Headers.Contains("Set-Cookie"));
                    Assert.Contains("session-unavailable-title", await httpResponseMessage_Unavailable.Content.ReadAsStringAsync(), StringComparison.Ordinal);
                }

                httpStatusCode = HttpStatusCode.OK;
                using HttpResponseMessage httpResponseMessage_Active = await httpClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Active.StatusCode);
                Assert.True(httpResponseMessage_Active.Headers.CacheControl?.NoStore);
                Assert.Contains("data-digi-session=\"required\"", await httpResponseMessage_Active.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.All(scriptedWebApi.Requests, request => Assert.Equal(DiGi.User.WebAPI.UI.Constants.Default.UserSessionUri, request.RequestUri?.ToString()));
            Assert.Equal(4 * paths.Length, scriptedWebApi.Requests.Count);

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests that a public page asks nothing about the session, also with a cookie: the header goes by the cookie, the page is not marked as one that needs a session, and it links the styles of the notice an ended session shows.
        /// </summary>
        [Fact]
        public async Task PublicPages_Session()
        {
            ScriptedWebApi scriptedWebApi = new((request, body) => new HttpResponseMessage(HttpStatusCode.Unauthorized));

            await using WebApplication webApplication = await SessionWebApplicationAsync(scriptedWebApi);
            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=some-token");

            foreach (string path in new[] { "/", "/about", "/typology" })
            {
                string body = await httpClient.GetStringAsync(path);
                Assert.DoesNotContain("data-digi-session=\"required\"", body, StringComparison.Ordinal);
                Assert.Contains("/css/session.css", body, StringComparison.Ordinal);
                Assert.Contains("<a id=\"gis-user-login\" class=\"gis-nav-toggle gis-nav-toggle-wide\" href=\"/login?returnUrl=" + Uri.EscapeDataString(path) + "\" hidden=\"hidden\">", body, StringComparison.Ordinal);
            }

            Assert.Contains("ortodata", await httpClient.GetStringAsync("/"), StringComparison.Ordinal);
            Assert.Empty(scriptedWebApi.Requests);

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests the sign-in view of this site: it shows why the visitor is there for a known reason and nothing for an unknown one, and its header is signed out when the session the request still carries has just been refused.
        /// </summary>
        [Fact]
        public async Task Login_Notice()
        {
            ScriptedWebApi scriptedWebApi = new((request, body) => new HttpResponseMessage(HttpStatusCode.Unauthorized));

            await using WebApplication webApplication = await SessionWebApplicationAsync(scriptedWebApi);
            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=some-token");

            string body_Ended = await httpClient.GetStringAsync("/login?reason=ended");
            Assert.Contains("<p class=\"digi-session-reason\" role=\"status\">Your session has ended. Sign in to continue.</p>", body_Ended, StringComparison.Ordinal);
            Assert.DoesNotContain("digi-node-bell", body_Ended, StringComparison.Ordinal);
            Assert.DoesNotContain("gis-harness-toggle", body_Ended, StringComparison.Ordinal);

            Assert.Contains("You have been logged out.", await httpClient.GetStringAsync("/login?reason=signedout"), StringComparison.Ordinal);
            Assert.DoesNotContain("digi-session-reason", await httpClient.GetStringAsync("/login?reason=other"), StringComparison.Ordinal);

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Starts the pages of this site over a scripted service.
        /// </summary>
        /// <param name="scriptedWebApi">The service every HTTP client of the site reaches.</param>
        /// <returns>The started application, to be disposed by the caller.</returns>
        private static async Task<WebApplication> SessionWebApplicationAsync(ScriptedWebApi scriptedWebApi)
        {
            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await DiGi.User.WebAPI.UI.Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new HandlerHttpClientFactory(scriptedWebApi));
            webApplicationBuilder.Services.AddControllersWithViews()
                .AddApplicationPart(typeof(DiGi.GIS.WebAPI.UI.Controllers.HomeController).Assembly)
                .AddApplicationPart(typeof(UserController).Assembly);

            WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            return webApplication;
        }

        /// <summary>
        /// Whether a response deletes the session cookie.
        /// </summary>
        private static bool IsSessionCookieDeleted(HttpResponseMessage httpResponseMessage)
        {
            return httpResponseMessage.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values) && values.Any(x => x.StartsWith($"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=; expires=Thu, 01 Jan 1970", StringComparison.Ordinal));
        }
    }
}
