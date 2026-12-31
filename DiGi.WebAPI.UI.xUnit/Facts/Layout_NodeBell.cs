using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that this site's <c>_Layout</c> renders the node bell of DiGi.User.WebAPI.UI (DiGi.Node D62): once, before the Profile button, for a visitor with a session, and not at all for one without. Rendered through the real MVC pipeline on <c>GET /about</c>, which asks nothing of any service.
        /// </summary>
        [Fact]
        public async Task Layout_NodeBell()
        {
            SessionStub sessionStub = new(() => HttpStatusCode.OK);

            await using WebApplication webApplication = await SessionWebApplicationAsync(sessionStub);

            using HttpClient httpClient = webApplication.GetTestClient();

            string body_SignedOut = await httpClient.GetStringAsync("about");
            Assert.DoesNotContain("digi-node-bell", body_SignedOut, StringComparison.Ordinal);

            httpClient.DefaultRequestHeaders.Add("Cookie", $"{DiGi.User.WebAPI.UI.Constants.Default.UserTokenCookieName}=good-token");
            string body = await httpClient.GetStringAsync("about");

            int index_Bell = body.IndexOf("id=\"digi-node-bell\"", StringComparison.Ordinal);
            Assert.InRange(index_Bell, 0, body.IndexOf("id=\"gis-user-toggle\"", StringComparison.Ordinal));
            Assert.Equal(index_Bell, body.LastIndexOf("id=\"digi-node-bell\"", StringComparison.Ordinal));
            Assert.Contains("/css/node-bell.css", body, StringComparison.Ordinal);
            Assert.Contains("digiUser.setupNodeBell('digi-node-bell');", body, StringComparison.Ordinal);

            Assert.Empty(sessionStub.RequestUris);

            await webApplication.StopAsync();
        }
    }
}
