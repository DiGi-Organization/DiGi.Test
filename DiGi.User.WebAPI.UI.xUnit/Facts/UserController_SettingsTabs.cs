using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the shape of the settings routes: exactly six of them (<c>/settings</c> and the five tab addresses), each with exactly one <c>[HttpGet]</c> on one public action and a route name of its own, as <c>Coding - WebAPI Contracts.md</c> requires.
        /// </summary>
        [Fact]
        public void UserController_SettingsRoutes()
        {
            MethodInfo[] methodInfos =
            [
                .. typeof(UserController).GetMethods()
                    .Where(methodInfo => methodInfo.GetCustomAttributes<HttpGetAttribute>().Any(httpGetAttribute => httpGetAttribute.Template?.StartsWith("/settings", StringComparison.Ordinal) == true))
                    .OrderBy(methodInfo => methodInfo.Name)
            ];

            string[] names_Expected = ["Settings", "SettingsAccountAsync", "SettingsIntegrationsAsync", "SettingsNodesAsync", "SettingsNodesDownloadAsync", "SettingsNodesPairAsync"];
            Assert.Equal(names_Expected, methodInfos.Select(methodInfo => methodInfo.Name));

            List<string> routeNames = [];

            foreach (MethodInfo methodInfo in methodInfos)
            {
                Assert.True(methodInfo.IsPublic, $"{methodInfo.Name} is not public; MVC cannot route to it.");
                Assert.Single(methodInfo.GetCustomAttributes<HttpGetAttribute>());

                HttpGetAttribute httpGetAttribute = methodInfo.GetCustomAttributes<HttpGetAttribute>().Single();
                Assert.False(string.IsNullOrWhiteSpace(httpGetAttribute.Name), $"{methodInfo.Name} has no route name.");
                routeNames.Add(httpGetAttribute.Name!);
            }

            Assert.Equal(routeNames.Count, routeNames.Distinct().Count());
        }

        /// <summary>
        /// Tests the settings pages through the real MVC pipeline (<c>UseTestServer</c>): <c>GET /settings</c> answers 302 to <c>/settings/account</c>; a signed-out visitor is sent to the sign-in page with the tab's own address (query string included) as <c>returnUrl</c>; a listed tab answers 200 with its shipped view and no tab bar, because the tabs are entries of the host's menu (<see cref="UserController_SettingsMenu"/>); a tab this host does not list in <see cref="UserWebAPIUIOptions.SettingsTabs"/> answers 404, signed in or not. The page fills itself from <c>user/me</c> in the browser, so the user service is asked only whether the session is good, once for each page shown.
        /// </summary>
        [Fact]
        public async Task UserController_SettingsTabs()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));

            // This host offers Account and Nodes, but not Integrations.
            webApplicationBuilder.Services.Configure<UserWebAPIUIOptions>(userWebAPIUIOptions => userWebAPIUIOptions.SettingsTabs = [Constants.SettingsTab.Account, Constants.SettingsTab.Nodes]);
            webApplicationBuilder.Services.AddControllersWithViews().AddApplicationPart(typeof(UserController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();

            // The navigation link and every bookmark keep working.
            using HttpResponseMessage httpResponseMessage_Root = await httpClient.GetAsync("settings");
            Assert.Equal(HttpStatusCode.Redirect, httpResponseMessage_Root.StatusCode);
            Assert.Equal("/settings/account", httpResponseMessage_Root.Headers.Location?.ToString());

            // Signed out: each tab sends the visitor to the sign-in page carrying its own address, query string
            // included, so a deep link (a pairing code, a job id) survives the round trip.
            using HttpResponseMessage httpResponseMessage_SignedOut = await httpClient.GetAsync("settings/nodes");
            Assert.Equal(HttpStatusCode.Redirect, httpResponseMessage_SignedOut.StatusCode);
            Assert.Equal("/login?returnUrl=%2Fsettings%2Fnodes", httpResponseMessage_SignedOut.Headers.Location?.ToString());

            using HttpResponseMessage httpResponseMessage_PairSignedOut = await httpClient.GetAsync("settings/nodes/pair?code=abc");
            Assert.Equal(HttpStatusCode.Redirect, httpResponseMessage_PairSignedOut.StatusCode);
            Assert.Equal("/login?returnUrl=%2Fsettings%2Fnodes%2Fpair%3Fcode%3Dabc", httpResponseMessage_PairSignedOut.Headers.Location?.ToString());

            // A tab this host does not list is a 404 before the sign-in check: it does not exist here at all.
            using HttpResponseMessage httpResponseMessage_UnlistedSignedOut = await httpClient.GetAsync("settings/integrations");
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_UnlistedSignedOut.StatusCode);

            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

            foreach (string path in new[] { "settings/account", "settings/nodes", "settings/nodes/download", "settings/nodes/pair?code=abc" })
            {
                using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);

                string body = await httpResponseMessage.Content.ReadAsStringAsync();

                // The shipped view with its stylesheet; the other tabs are reached from the menu of the host's header.
                Assert.Contains("/css/settings.css", body, StringComparison.Ordinal);
                Assert.DoesNotContain("settings-tab\"", body, StringComparison.Ordinal);
                Assert.DoesNotContain("href=\"/settings/integrations\"", body, StringComparison.Ordinal);
                Assert.DoesNotContain("Return to Main Menu", body, StringComparison.Ordinal);
            }

            // The pairing route renders the Nodes view in pairing mode.
            using HttpResponseMessage httpResponseMessage_Pair = await httpClient.GetAsync("settings/nodes/pair?code=abc");
            Assert.Contains("settings-nodes-pairing", await httpResponseMessage_Pair.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            // Signed in, the tab this host does not list still answers 404.
            using HttpResponseMessage httpResponseMessage_Unlisted = await httpClient.GetAsync("settings/integrations");
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Unlisted.StatusCode);

            // Five pages were shown; the signed-out visits and the tab this host does not list asked nothing.
            Assert.Equal(5, userServiceStub.Requests.Count);
            Assert.All(userServiceStub.Requests, request => Assert.Equal(Constants.Default.UserSessionUri, request.RequestUri?.ToString()));

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests <c>_SettingsMenu</c>, the entries a host's layout puts in its Profile menu: one link for each tab the host lists in <see cref="UserWebAPIUIOptions.SettingsTabs"/>, in that order, none for a tab it does not list, and <c>aria-current="page"</c> on the entry whose address the page has, a page below it included.
        /// </summary>
        [Fact]
        public async Task UserController_SettingsMenu()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.Configure<UserWebAPIUIOptions>(userWebAPIUIOptions => userWebAPIUIOptions.SettingsTabs = [Constants.SettingsTab.Account, Constants.SettingsTab.Nodes]);
            webApplicationBuilder.Services.AddControllersWithViews()
                .AddApplicationPart(Assembly.GetExecutingAssembly())
                .AddApplicationPart(typeof(UserController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

            foreach ((string path, string href_Current) in new[] { ("settings/account", "/settings/account"), ("settings/nodes", "/settings/nodes"), ("settings/nodes/download", "/settings/nodes") })
            {
                string body = await httpClient.GetStringAsync(path);
                string menu = body[body.IndexOf("<nav id=\"test-menu\">", StringComparison.Ordinal)..body.IndexOf("</nav>", StringComparison.Ordinal)];

                Match[] matches = [.. Regex.Matches(menu, "<a [^>]*href=\"([^\"]+)\"[^>]*>").Cast<Match>()];
                Assert.Equal(["/settings/account", "/settings/nodes"], matches.Select(match => match.Groups[1].Value));

                Match match_Current = Assert.Single<Match>(matches, match => match.Value.Contains("aria-current=\"page\"", StringComparison.Ordinal));
                Assert.Equal(href_Current, match_Current.Groups[1].Value);
            }

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests what a host does with the shipped views (D50): the host's own <c>_ViewStart</c> and layout wrap a view
        /// the library ships, so the pages appear inside the host's chrome, and a view the host places at the same path
        /// overrides the shipped one, so a single tab can be restyled without forking the library. The fixture views are
        /// compiled into this test assembly and added as an application part first, the way a host's own parts come
        /// before the library's.
        /// </summary>
        [Fact]
        public async Task UserController_SettingsHostViews()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.AddControllersWithViews()
                .AddApplicationPart(Assembly.GetExecutingAssembly())
                .AddApplicationPart(typeof(UserController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

            // The host's _ViewStart and layout wrap the shipped Nodes view.
            using HttpResponseMessage httpResponseMessage_Nodes = await httpClient.GetAsync("settings/nodes");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Nodes.StatusCode);
            string body_Nodes = await httpResponseMessage_Nodes.Content.ReadAsStringAsync();
            Assert.Contains("DIGI-TEST-LAYOUT", body_Nodes, StringComparison.Ordinal);
            Assert.Contains("settings-nodes-machines", body_Nodes, StringComparison.Ordinal);

            // The host's own view at the same path wins over the shipped Account view.
            using HttpResponseMessage httpResponseMessage_Account = await httpClient.GetAsync("settings/account");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Account.StatusCode);
            string body_Account = await httpResponseMessage_Account.Content.ReadAsStringAsync();
            Assert.Contains("DIGI-TEST-OVERRIDE", body_Account, StringComparison.Ordinal);
            Assert.DoesNotContain("settings-hero-card", body_Account, StringComparison.Ordinal);

            Assert.All(userServiceStub.Requests, request => Assert.Equal(Constants.Default.UserSessionUri, request.RequestUri?.ToString()));

            await webApplication.StopAsync();
        }
    }
}
