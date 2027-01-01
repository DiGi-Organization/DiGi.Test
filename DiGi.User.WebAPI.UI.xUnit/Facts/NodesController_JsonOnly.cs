using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests through the real MVC pipeline (<c>UseTestServer</c>) that every POST action of <see cref="NodesController"/> accepts JSON only - the CSRF defence that stands in for an antiforgery token.
        /// <para>The three content types an HTML form can send (<c>application/x-www-form-urlencoded</c>, <c>multipart/form-data</c>, <c>text/plain</c>) and a request with no content type at all answer 415, never reach the DiGi Node service and never touch the cookie - on every relay route, <c>user/nodes/remove</c> and <c>user/nodes/jobs/cancel</c> included, since a state change is a POST here even where the upstream verb is a DELETE.</para>
        /// <para>With <c>application/json</c> each action runs: <c>user/nodes/settings</c> relays the change (200, the upstream address asked).</para>
        /// </summary>
        [Fact]
        public async Task NodesController_JsonOnly()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"Key":"nodes.maxPerAccount"}"""));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(NodesController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();

            foreach (string path in new string[] { "user/nodes/remove", "user/nodes/machine/settings", "user/nodes/default", "user/nodes/dispute/clear", "user/nodes/pairing/approve", "user/nodes/jobs", "user/nodes/jobs/cancel", "user/nodes/workflows/pause", "user/nodes/workflows/resume", "user/nodes/workflows/series/pause", "user/nodes/workflows/series/remove", "user/nodes/workflows/series/resume", "user/nodes/workflows/series/stop", "user/nodes/workflows/series/cancel", "user/nodes/jobs/rerun", "user/nodes/events/read", "user/nodes/notifications", "user/nodes/settings", "user/nodes/workflows", "user/nodes/workflows/cancel", "user/nodes/artifacts/pin", "user/nodes/ai/permissions", "user/nodes/ai/pause", "user/nodes/jobs/approve", "user/nodes/jobs/deny", "user/nodes/workflows/approve", "user/nodes/workflows/deny", "user/nodes/estimates", "user/nodes/setups", "user/nodes/setups/update", "user/nodes/setups/remove", "user/nodes/jobs/remove", "user/nodes/workflows/remove" })
            {
                foreach (HttpContent? httpContent in HttpContents_Form())
                {
                    using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, path) { Content = httpContent };
                    httpRequestMessage.Headers.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

                    using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);

                    string contentType = httpContent?.Headers.ContentType?.MediaType ?? "(none)";
                    Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.UnsupportedMediaType, $"POST {path} with {contentType} answered {(int)httpResponseMessage.StatusCode}, not 415.");
                    Assert.False(httpResponseMessage.Headers.Contains("Set-Cookie"), $"POST {path} with {contentType} touched the cookie.");
                }
            }

            Assert.Empty(userServiceStub.Requests);

            using HttpRequestMessage httpRequestMessage_Settings = new(HttpMethod.Post, "user/nodes/settings") { Content = new StringContent("""{"Key":"nodes.maxPerAccount","Value":5}""", Encoding.UTF8, "application/json") };
            httpRequestMessage_Settings.Headers.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");
            using HttpResponseMessage httpResponseMessage_Settings = await httpClient.SendAsync(httpRequestMessage_Settings);

            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Settings.StatusCode);
            Assert.Equal(Constants.Default.NodeUserSettingsUri, userServiceStub.Requests[^1].RequestUri?.ToString());

            await webApplication.StopAsync();
        }
    }
}
