using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the results map page (DiGi.GIS.WebAPI.UI#105) holds every element <c>wwwroot/js/results-map.js</c> reads, loads the shared drawing before it, and leads back to the Jobs tab of the Nodes page. What depends on the values starts hidden: the "Calculated only" choice and "Adjust colours". Rendered through the real MVC pipeline; the page asks the service only whether the session is good.
        /// </summary>
        [Fact]
        public async Task NodesMapController_View()
        {
            ScriptedWebApi scriptedWebApi = new((request, body) => new HttpResponseMessage(HttpStatusCode.OK));

            await using WebApplication webApplication = await SessionWebApplicationAsync(scriptedWebApi);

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

            Assert.Contains("href=\"/settings/nodes#jobs\"", body, StringComparison.Ordinal);
            Assert.Matches("<label id=\"results-calculated\"[^>]* hidden", body);
            Assert.Matches("<button [^>]*id=\"results-adjust\"[^>]* hidden", body);
            Assert.InRange(body.IndexOf("/js/dot-map.js", StringComparison.Ordinal), 0, body.IndexOf("/js/results-map.js", StringComparison.Ordinal));

            await webApplication.StopAsync();
        }
    }
}
