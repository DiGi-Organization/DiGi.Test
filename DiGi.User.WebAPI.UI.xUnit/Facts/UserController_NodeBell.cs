using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the bell of the site header (<c>Views/Shared/_NodeBell.cshtml</c>, 10 §2.5) as a host's layout renders it: with a session and the Nodes tab listed it brings its stylesheet, its hooks, its addresses resolved and its wiring call; without a session, and on a host that does not list the Nodes tab, it renders nothing. Nothing is asked of the upstream.
        /// </summary>
        [Fact]
        public async Task UserController_NodeBell()
        {
            foreach (bool nodesListed in new[] { true, false })
            {
                UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(System.Net.HttpStatusCode.OK));

                WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
                webApplicationBuilder.WebHost.UseTestServer();
                await Modify.InitializeAsync(webApplicationBuilder.Services);
                webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
                if (!nodesListed)
                {
                    webApplicationBuilder.Services.Configure<UserWebAPIUIOptions>(userWebAPIUIOptions => userWebAPIUIOptions.SettingsTabs = [Constants.SettingsTab.Account]);
                }

                webApplicationBuilder.Services.AddControllersWithViews()
                    .AddApplicationPart(Assembly.GetExecutingAssembly())
                    .AddApplicationPart(typeof(UserController).Assembly);

                await using WebApplication webApplication = webApplicationBuilder.Build();
                webApplication.MapControllers();
                await webApplication.StartAsync();

                using HttpClient httpClient = webApplication.GetTestClient();

                string body_SignedOut = await httpClient.GetStringAsync("bell-page");
                Assert.DoesNotContain("digi-node-bell", body_SignedOut, StringComparison.Ordinal);

                httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");
                string body = await httpClient.GetStringAsync("bell-page");

                if (nodesListed)
                {
                    foreach (string role in new[] { "bell-button", "bell-count", "bell-panel", "bell-list" })
                    {
                        Assert.Contains($"data-role=\"{role}\"", body, StringComparison.Ordinal);
                    }

                    Assert.Contains("id=\"digi-node-bell\"", body, StringComparison.Ordinal);
                    Assert.Contains("href=\"/css/node-bell.css", body, StringComparison.Ordinal);
                    Assert.Contains("href=\"/settings/nodes#settings-nodes-activity\"", body, StringComparison.Ordinal);
                    Assert.Contains("digiUser.setupNodeBell('digi-node-bell');", body, StringComparison.Ordinal);
                }
                else
                {
                    Assert.DoesNotContain("digi-node-bell", body, StringComparison.Ordinal);
                }

                Assert.Empty(userServiceStub.Requests);

                await webApplication.StopAsync();
            }
        }
    }
}
