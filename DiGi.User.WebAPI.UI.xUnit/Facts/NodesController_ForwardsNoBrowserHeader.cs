using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests through the real MVC pipeline (<c>UseTestServer</c>) that no header of the browser reaches the upstream request of <see cref="NodesController"/>, <c>X-DiGi-Subject</c> and <c>X-DiGi-Client-IP</c> included (10 §6, D63): the relay builds the upstream request itself and carries only the session token it read from the cookie.
        /// <para>A GET and a POST are sent with the headers a page and a script could add - <c>Cookie</c>, <c>X-DiGi-Subject</c>, <c>X-DiGi-Client-IP</c>, <c>CF-Connecting-IP</c>, a custom header, <c>Referer</c>, <c>Origin</c> and <c>User-Agent</c> - and the recorded upstream request carries exactly one header of its own, <c>Authorization: Bearer good-token</c>, plus the content headers of the JSON body.</para>
        /// </summary>
        [Fact]
        public async Task NodesController_ForwardsNoBrowserHeader()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}"));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(NodesController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();

            using HttpRequestMessage httpRequestMessage_Get = new(HttpMethod.Get, "user/nodes/events?take=5");
            using HttpRequestMessage httpRequestMessage_Post = new(HttpMethod.Post, "user/nodes/settings") { Content = new StringContent("""{"Key":"nodes.maxPerAccount","Value":5}""", Encoding.UTF8, "application/json") };

            using HttpRequestMessage httpRequestMessage_Counties = new(HttpMethod.Get, "user/nodes/counties?text=ryb");

            foreach (HttpRequestMessage httpRequestMessage in new HttpRequestMessage[] { httpRequestMessage_Get, httpRequestMessage_Post, httpRequestMessage_Counties })
            {
                httpRequestMessage.Headers.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");
                httpRequestMessage.Headers.Add("X-DiGi-Subject", "Assistant");
                httpRequestMessage.Headers.Add("X-DiGi-Client-IP", "203.0.113.9");
                httpRequestMessage.Headers.Add("CF-Connecting-IP", "203.0.113.9");
                httpRequestMessage.Headers.Add("X-Custom-Test", "1");
                httpRequestMessage.Headers.Add("Referer", "https://elsewhere.example/page");
                httpRequestMessage.Headers.Add("Origin", "https://elsewhere.example");
                httpRequestMessage.Headers.Add("User-Agent", "A browser");

                using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            Assert.Equal(3, userServiceStub.Headers.Count);

            // The county search is the service's anonymous route: no header at all goes with it, not even the token.
            Assert.Empty(userServiceStub.Headers[2]);

            foreach (List<string> headerLines in userServiceStub.Headers.Take(2))
            {
                Assert.Contains("Authorization: Bearer good-token", headerLines);
                Assert.Single(headerLines, x => x.StartsWith("Authorization:", StringComparison.Ordinal));

                // The only headers the relay sends are its own; every one the browser added is dropped.
                List<string> names = headerLines
                    .Select(x => x.Split(':')[0])
                    .Where(x => x is not ("Content-Type" or "Content-Length" or "Content-Encoding"))
                    .ToList();

                Assert.Equal(["Authorization"], names);
            }

            await webApplication.StopAsync();
        }
    }
}
