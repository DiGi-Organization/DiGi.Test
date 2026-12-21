using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.WebAPI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies <c>GET node/releases/current</c> through a host wired by <c>Modify.InitializeAsync</c>: anonymous, 404 while nothing is published, the release once the file is there and 503 when it cannot be read.
        /// <para>The kill switch is off here: it does not apply to this route.</para>
        /// </summary>
        /// <returns>A task that completes when the fact is verified.</returns>
        [MediumFact]
        public async Task NodeReleaseController_Current()
        {
            string directory = TemporaryDirectory();
            string directory_Releases = Path.Combine(directory, "releases");
            Directory.CreateDirectory(directory_Releases);
            WriteNodeConfiguration(directory, false, "releases", DateTime.UtcNow);

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            webApplicationBuilder.Services.AddSingleton(new NodeServiceState(directory));
            await webApplicationBuilder.Services.InitializeAsync();
            webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(NodeReleaseController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();

            using HttpResponseMessage httpResponseMessage_Missing = await httpClient.GetAsync("node/releases/current");
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Missing.StatusCode);

            NodeRelease nodeRelease = new("0.1.0", new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero), 1234, new string('a', 64), "Setup.exe");
            File.WriteAllText(Path.Combine(directory_Releases, Constants.FileName.NodeRelease), Core.Convert.ToSystem_String(nodeRelease));

            using HttpResponseMessage httpResponseMessage_Published = await httpClient.GetAsync("node/releases/current");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Published.StatusCode);

            NodeRelease? nodeRelease_Answer = Core.Convert.ToDiGi<NodeRelease>(await httpResponseMessage_Published.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeRelease_Answer);
            Assert.Equal(nodeRelease.Version, nodeRelease_Answer.Version);
            Assert.Equal(nodeRelease.ReleasedAt, nodeRelease_Answer.ReleasedAt);
            Assert.Equal(nodeRelease.Size, nodeRelease_Answer.Size);
            Assert.Equal(nodeRelease.Sha256, nodeRelease_Answer.Sha256);
            Assert.Equal(nodeRelease.FileName, nodeRelease_Answer.FileName);

            File.WriteAllText(Path.Combine(directory_Releases, Constants.FileName.NodeRelease), "{");

            using HttpResponseMessage httpResponseMessage_Broken = await httpClient.GetAsync("node/releases/current");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, httpResponseMessage_Broken.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(Constants.Default.RetryAfterSeconds), httpResponseMessage_Broken.Headers.RetryAfter?.Delta);
            Assert.Equal(NodeErrorCode.ReleaseUnreadable, Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Broken.Content.ReadAsStringAsync())?.FirstOrDefault()?.Code);
        }
    }
}
