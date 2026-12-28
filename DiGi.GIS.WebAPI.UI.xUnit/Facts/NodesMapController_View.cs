using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the results map page (DiGi.GIS.WebAPI.UI#105) holds every element <c>wwwroot/js/results-map.js</c> reads, loads the shared drawing before it, and leads back to the Jobs tab of the Nodes page. What depends on the values starts hidden: the "Calculated only" choice and "Adjust colours". Rendered through the real MVC pipeline; the page asks nothing of any service.
        /// </summary>
        [Fact]
        public async Task NodesMapController_View()
        {
            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await DiGi.User.WebAPI.UI.Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddControllersWithViews()
                .AddApplicationPart(typeof(DiGi.GIS.WebAPI.UI.Controllers.HomeController).Assembly)
                .AddApplicationPart(typeof(UserController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=good-token");
            string body = await httpClient.GetStringAsync("nodes/map?id=aaaaaaaa-1111-4111-8111-111111111111");

            foreach (string id in new[]
            {
                "results-page", "results-title", "results-progress", "results-run", "results-check", "results-status", "results-overview", "results-work",
                "results-value", "results-calculated", "results-calculated-only", "results-adjust",
                "results-viewport", "results-map", "results-map-outline", "results-map-points", "results-map-marker", "results-map-label", "results-legend",
                "results-building-empty", "results-building-list", "results-building-links", "results-building-details",
                "results-table-section", "results-table-count", "results-table", "results-table-head", "results-table-body", "results-table-spacer", "results-table-slice"
            })
            {
                Assert.Contains($"id=\"{id}\"", body, StringComparison.Ordinal);
            }

            Assert.Contains("href=\"/settings/nodes#settings-nodes-jobs\"", body, StringComparison.Ordinal);
            Assert.Matches("<label id=\"results-calculated\"[^>]* hidden", body);
            Assert.Matches("<button [^>]*id=\"results-adjust\"[^>]* hidden", body);
            Assert.InRange(body.IndexOf("/js/dot-map.js", StringComparison.Ordinal), 0, body.IndexOf("/js/results-map.js", StringComparison.Ordinal));

            await webApplication.StopAsync();
        }
    }
}
