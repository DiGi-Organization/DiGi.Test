using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests where <b>Show on map</b> of the Nodes tab leads (DiGi.GIS.WebAPI.UI#105): the page carries the host's <see cref="UserWebAPIUIOptions.ResultsMapUrl"/>, a path of the host resolved against it and a full address as it is, and carries nothing for a host that sets none, whose Jobs then show no such button.
        /// </summary>
        [Theory]
        [InlineData("~/nodes/map", "data-url=\"/nodes/map\"")]
        [InlineData("https://gis.example.org/nodes/map", "data-url=\"https://gis.example.org/nodes/map\"")]
        [InlineData(null, null)]
        public async Task UserController_ResultsMapUrl(string? resultsMapUrl, string? attribute)
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.Configure<UserWebAPIUIOptions>(userWebAPIUIOptions => userWebAPIUIOptions.ResultsMapUrl = resultsMapUrl);
            webApplicationBuilder.Services.AddControllersWithViews().AddApplicationPart(typeof(UserController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

            foreach (string path in new[] { "settings/nodes", "settings/nodes/pair?code=abc" })
            {
                using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);

                string body = await httpResponseMessage.Content.ReadAsStringAsync();
                if (attribute is null)
                {
                    Assert.DoesNotContain("data-role=\"results-map\"", body, StringComparison.Ordinal);
                }
                else
                {
                    Assert.Contains(attribute, body, StringComparison.Ordinal);
                }
            }

            await webApplication.StopAsync();
        }
    }
}
