using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests through the real MVC pipeline the results map and overview routes of <see cref="NodesController"/> (10 §6, 25 §4 and §5): each renames the path only, every query parameter arrives under the service's own name and value, a parameter the page left out is not sent, and only the session token goes with the request.
        /// <para>A 200 body is passed through; 202 while the comparison waits, 404, 429 and 503 are mirrored without a body; without a cookie the answer is 401, and a map without a workflow identifier is 400, with nothing asked in either case.</para>
        /// </summary>
        [Fact]
        public async Task NodesController_Results()
        {
            Guid id = new("11111111-2222-4333-8444-555555555555");

            // Characters that end or split a query value unless they are escaped again.
            string parameters = """{"radii":[0,50],"note":"a & b = c+d #e"}""";

            HttpStatusCode httpStatusCode = HttpStatusCode.OK;
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(httpStatusCode, """{"CountyId":3}"""));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(NodesController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();

            async Task<(HttpStatusCode StatusCode, string Text)> GetAsync(string requestUri, bool isSignedIn = true)
            {
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, requestUri);
                if (isSignedIn)
                {
                    httpRequestMessage.Headers.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");
                }

                httpRequestMessage.Headers.Add("X-DiGi-Subject", "Assistant");

                using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);
                return (httpResponseMessage.StatusCode, await httpResponseMessage.Content.ReadAsStringAsync());
            }

            string map = "user/nodes/workflows/map?id=" + id.ToString("D", CultureInfo.InvariantCulture);
            string overview = "user/nodes/results/overview?workflow=solar.buildingradiation&countyId=3&parameters=" + Uri.EscapeDataString(parameters);

            foreach (string requestUri in new string[] { map + "&value=energy%20%26%20area&after=42", map, overview + "&version=1.0.0", overview })
            {
                Assert.Equal((HttpStatusCode.OK, """{"CountyId":3}"""), await GetAsync(requestUri));
            }

            string mapUri = Constants.Default.NodeUserWorkflowsUri + "/" + id.ToString("D", CultureInfo.InvariantCulture) + "/map";
            string overviewUri = Constants.Default.NodeUserResultsOverviewUri + "?workflow=solar.buildingradiation&countyId=3&parameters=" + Uri.EscapeDataString(parameters);

            Assert.Equal(
                [
                    (HttpMethod.Get, mapUri + "?value=energy%20%26%20area&after=42"),
                    (HttpMethod.Get, mapUri),
                    (HttpMethod.Get, overviewUri + "&version=1.0.0"),
                    (HttpMethod.Get, overviewUri)
                ],
                userServiceStub.Requests.Select(x => (x.Method, x.RequestUri!.AbsoluteUri)));
            Assert.All(userServiceStub.Headers, x => Assert.Equal(["Authorization: Bearer good-token"], x));

            foreach (HttpStatusCode httpStatusCode_Refused in new HttpStatusCode[] { HttpStatusCode.Accepted, HttpStatusCode.NotFound, HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable })
            {
                httpStatusCode = httpStatusCode_Refused;

                foreach (string requestUri in new string[] { map, overview })
                {
                    (HttpStatusCode statusCode, string text) = await GetAsync(requestUri);
                    Assert.Equal(httpStatusCode_Refused, statusCode);
                    Assert.DoesNotContain("CountyId", text, StringComparison.Ordinal);
                }
            }

            int count = userServiceStub.Requests.Count;

            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(map, false)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(overview, false)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync("user/nodes/workflows/map")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync("user/nodes/workflows/map?id=" + Guid.Empty.ToString("D", CultureInfo.InvariantCulture))).StatusCode);

            Assert.Equal(count, userServiceStub.Requests.Count);

            await webApplication.StopAsync();
        }
    }
}
