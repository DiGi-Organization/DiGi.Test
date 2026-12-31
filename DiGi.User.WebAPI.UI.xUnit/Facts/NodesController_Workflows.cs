using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the workflow routes of <see cref="NodesController"/>: each renames the path only, the list keeps <c>state</c> and <c>take</c>, a start is forwarded as the page sent it, a cancel, a pause and a resume carry the empty JSON object, a pin carries <c>Pinned</c> with the identifier in the path, and an identifier that is not 64 hexadecimal digits is refused with 400 and nothing asked.
        /// </summary>
        [Fact]
        public async Task NodesController_Workflows()
        {
            Guid id = new("11111111-2222-4333-8444-555555555555");
            string sha256 = new('a', 64);

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}"));
            NodesController NodesController_User() => NodesController_Stub(userServiceStub, HttpContext_User("good-token"));

            await NodesController_User().GetWorkflowDefinitionsAsync();
            await NodesController_User().GetWorkflowsAsync(3, 10);
            await NodesController_User().GetWorkflowAsync(id);

            JsonObject jsonObject = [];
            jsonObject["Name"] = "solar";
            jsonObject["Version"] = "1.0.0";
            await NodesController_User().CreateWorkflowAsync(jsonObject);
            await NodesController_User().CancelWorkflowAsync(new UserNodeWorkflowCancelParameter() { Id = id });
            await NodesController_User().PauseWorkflowAsync(new UserNodeWorkflowPauseParameter() { Id = id });
            await NodesController_User().ResumeWorkflowAsync(new UserNodeWorkflowPauseParameter() { Id = id });
            await NodesController_User().GetWorkflowSeriesAsync(20);
            await NodesController_User().PauseWorkflowSeriesAsync(new UserNodeWorkflowSeriesParameter() { Id = id });
            await NodesController_User().ResumeWorkflowSeriesAsync(new UserNodeWorkflowSeriesParameter() { Id = id });
            await NodesController_User().StopWorkflowSeriesAsync(new UserNodeWorkflowSeriesParameter() { Id = id });
            await NodesController_User().CancelWorkflowSeriesAsync(new UserNodeWorkflowSeriesParameter() { Id = id });
            await NodesController_User().PinArtifactAsync(new UserNodeArtifactPinParameter() { Sha256 = sha256, Pinned = true });
            // The job list without the jobs of workflows, which stand in their workflow's row.
            await NodesController_User().GetJobsAsync(null, 20, true);

            Assert.Equal(
                [
                    (HttpMethod.Get, Constants.Default.NodeUserWorkflowsUri + "/definitions", null),
                    (HttpMethod.Get, Constants.Default.NodeUserWorkflowsUri + "?state=3&take=10", null),
                    (HttpMethod.Get, Constants.Default.NodeUserWorkflowsUri + "/" + id.ToString("D"), null),
                    (HttpMethod.Post, Constants.Default.NodeUserWorkflowsUri, """{"Name":"solar","Version":"1.0.0"}"""),
                    (HttpMethod.Post, Constants.Default.NodeUserWorkflowsUri + "/" + id.ToString("D") + "/cancel", "{}"),
                    (HttpMethod.Post, Constants.Default.NodeUserWorkflowsUri + "/" + id.ToString("D") + "/pause", "{}"),
                    (HttpMethod.Post, Constants.Default.NodeUserWorkflowsUri + "/" + id.ToString("D") + "/resume", "{}"),
                    (HttpMethod.Get, Constants.Default.NodeUserWorkflowsUri + "/series?take=20", null),
                    (HttpMethod.Post, Constants.Default.NodeUserWorkflowsUri + "/series/" + id.ToString("D") + "/pause", "{}"),
                    (HttpMethod.Post, Constants.Default.NodeUserWorkflowsUri + "/series/" + id.ToString("D") + "/resume", "{}"),
                    (HttpMethod.Post, Constants.Default.NodeUserWorkflowsUri + "/series/" + id.ToString("D") + "/stop", "{}"),
                    (HttpMethod.Post, Constants.Default.NodeUserWorkflowsUri + "/series/" + id.ToString("D") + "/cancel", "{}"),
                    (HttpMethod.Post, Constants.Default.NodeUserArtifactsUri + "/" + sha256 + "/pin", """{"Pinned":true}"""),
                    (HttpMethod.Get, Constants.Default.NodeUserJobsUri + "?take=20&standalone=true", null)
                ],
                userServiceStub.Requests.ConvertAll(x => (x.Method, x.RequestUri!.ToString(), x.Body)));
            Assert.All(userServiceStub.Requests, x => Assert.Equal("Bearer good-token", x.Authorization));

            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            NodesController NodesController_Unused() => NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token"));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().GetWorkflowAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().CancelWorkflowAsync(new UserNodeWorkflowCancelParameter())));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().PauseWorkflowAsync(new UserNodeWorkflowPauseParameter())));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().ResumeWorkflowAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().CancelWorkflowSeriesAsync(new UserNodeWorkflowSeriesParameter())));
            foreach (string? sha256_Refused in new[] { null, "..", new string('a', 63), new string('a', 62) + "/.", new string('g', 64) })
            {
                Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().GetArtifactAsync(sha256_Refused)));
                Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().PinArtifactAsync(new UserNodeArtifactPinParameter() { Sha256 = sha256_Refused, Pinned = true })));
            }

            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().PinArtifactAsync(new UserNodeArtifactPinParameter() { Sha256 = sha256 })));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User(null)).GetArtifactAsync(sha256)));
            Assert.Empty(userServiceStub_Unused.Requests);
        }

        /// <summary>
        /// Tests through the real MVC pipeline that a downloaded artifact is always an attachment with <c>X-Content-Type-Options: nosniff</c> and the gzip type, whatever the service says, with the service's file name or else the identifier's; that another status is mirrored without a body; and that the service gets only the token.
        /// </summary>
        [Fact]
        public async Task NodesController_ArtifactDownload()
        {
            string sha256 = new('b', 64);
            byte[] bytes = [31, 139, 8, 0, 1, 2, 3];
            string? fileName = "County 1201.json.gz";
            HttpStatusCode httpStatusCode = HttpStatusCode.OK;

            UserServiceStub userServiceStub = new((httpRequestMessage, body) =>
            {
                HttpResponseMessage result = new(httpStatusCode) { Content = new ByteArrayContent(bytes) };
                result.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
                if (fileName is not null)
                {
                    result.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline") { FileNameStar = fileName };
                }

                return result;
            });

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(NodesController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

            foreach (string expected in new[] { "County 1201.json.gz", sha256 + ".gz" })
            {
                using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"user/nodes/artifacts?sha256={sha256}");

                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                Assert.Equal(bytes, await httpResponseMessage.Content.ReadAsByteArrayAsync());
                Assert.Equal("application/gzip", httpResponseMessage.Content.Headers.ContentType?.MediaType);
                Assert.Equal("attachment", httpResponseMessage.Content.Headers.ContentDisposition?.DispositionType);
                Assert.Equal(expected, httpResponseMessage.Content.Headers.ContentDisposition?.FileNameStar);
                Assert.Equal(["nosniff"], httpResponseMessage.Headers.GetValues("X-Content-Type-Options"));

                fileName = null;
            }

            Assert.Equal(Constants.Default.NodeUserArtifactsUri + "/" + sha256, userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Equal(["Authorization: Bearer good-token"], userServiceStub.Headers[0]);

            foreach (HttpStatusCode httpStatusCode_Refused in new[] { HttpStatusCode.NotFound, HttpStatusCode.Gone, HttpStatusCode.ServiceUnavailable })
            {
                httpStatusCode = httpStatusCode_Refused;
                using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"user/nodes/artifacts?sha256={sha256}");

                Assert.Equal(httpStatusCode_Refused, httpResponseMessage.StatusCode);
                Assert.Empty(await httpResponseMessage.Content.ReadAsByteArrayAsync());
            }

            await webApplication.StopAsync();
        }
    }
}
