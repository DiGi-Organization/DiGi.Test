using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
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
using System.Net.Http.Headers;
using System.Text;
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

            await using WebApplication webApplication = await ReleaseApplicationAsync(directory);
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

        /// <summary>
        /// Verifies <c>GET node/releases/{fileName}</c>: 404 without a folder and for a file that is not published, the whole file and a part of it, the headers of each kind, and that no other file of the server can be reached, however its name is written.
        /// </summary>
        /// <returns>A task that completes when the fact is verified.</returns>
        [MediumFact]
        public async Task NodeReleaseController_File()
        {
            string directory = TemporaryDirectory();
            string directory_Releases = Path.Combine(directory, "releases");
            WriteNodeConfiguration(directory, false, "releases", DateTime.UtcNow);

            await using WebApplication webApplication = await ReleaseApplicationAsync(directory);
            using HttpClient httpClient = webApplication.GetTestClient();

            const string fileName_Package = "DiGi.Node-0.1.1-stable-full.nupkg";
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(httpClient, fileName_Package));

            Directory.CreateDirectory(directory_Releases);
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(httpClient, fileName_Package));

            byte[] bytes = [.. Enumerable.Range(0, 1000).Select(x => (byte)x)];
            File.WriteAllBytes(Path.Combine(directory_Releases, fileName_Package), bytes);
            File.WriteAllBytes(Path.Combine(directory_Releases, ReleaseFileName.Setup), bytes);
            File.WriteAllText(Path.Combine(directory_Releases, ReleaseFileName.Index), "{}");
            File.WriteAllText(Path.Combine(directory_Releases, "secret.txt"), "secret");

            using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"node/releases/{fileName_Package}");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            Assert.Equal(bytes, await httpResponseMessage.Content.ReadAsByteArrayAsync());
            Assert.Contains("immutable", httpResponseMessage.Headers.CacheControl?.ToString());
            Assert.NotNull(httpResponseMessage.Headers.ETag);

            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, $"node/releases/{fileName_Package}");
            httpRequestMessage.Headers.Range = new RangeHeaderValue(900, null);
            httpRequestMessage.Headers.IfRange = new RangeConditionHeaderValue(httpResponseMessage.Headers.ETag);
            using HttpResponseMessage httpResponseMessage_Part = await httpClient.SendAsync(httpRequestMessage);
            Assert.Equal(HttpStatusCode.PartialContent, httpResponseMessage_Part.StatusCode);
            Assert.Equal(bytes[900..], await httpResponseMessage_Part.Content.ReadAsByteArrayAsync());

            using HttpResponseMessage httpResponseMessage_Setup = await httpClient.GetAsync($"node/releases/{ReleaseFileName.Setup}");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Setup.StatusCode);
            Assert.Equal("attachment", httpResponseMessage_Setup.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal(ReleaseFileName.Setup, httpResponseMessage_Setup.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
            Assert.Equal("nosniff", Assert.Single(httpResponseMessage_Setup.Headers.GetValues("X-Content-Type-Options")));
            Assert.True(httpResponseMessage_Setup.Headers.CacheControl?.NoCache);

            using HttpResponseMessage httpResponseMessage_Index = await httpClient.GetAsync($"node/releases/{ReleaseFileName.Index}");
            Assert.Equal("application/json", httpResponseMessage_Index.Content.Headers.ContentType?.MediaType);
            Assert.True(httpResponseMessage_Index.Headers.CacheControl?.NoCache);

            foreach (string name in new[] { "secret.txt", "release.json", "keylist.json", "..%2FNode.json", "..%5CNode.json", "%2e%2e%2fNode.json", "DiGi.Node-9.9.9-stable-full.nupkg", fileName_Package + "%3A%3A%24DATA", fileName_Package + "." })
            {
                Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(httpClient, name));
            }

            using (FileStream fileStream = new(Path.Combine(directory_Releases, fileName_Package), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusAsync(httpClient, fileName_Package));
            }
        }

        /// <summary>
        /// Verifies <c>GET node/releases/keys</c>: 404 without a list, the list with its signature exactly as published, its serial for the heartbeat, and 503 and serial 0 for a damaged one.
        /// </summary>
        /// <returns>A task that completes when the fact is verified.</returns>
        [MediumFact]
        public async Task NodeReleaseController_Keys()
        {
            string directory = TemporaryDirectory();
            string directory_Releases = Path.Combine(directory, "releases");
            string path = Path.Combine(directory_Releases, Constants.FileName.KeyList);
            Directory.CreateDirectory(directory_Releases);
            WriteNodeConfiguration(directory, false, "releases", DateTime.UtcNow);

            await using WebApplication webApplication = await ReleaseApplicationAsync(directory);
            using HttpClient httpClient = webApplication.GetTestClient();

            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(httpClient, "keys"));
            Assert.Equal(0, Create.KeyListSignedContent(directory_Releases).KeyListSerial());

            PackageKeyList packageKeyList = new(7, DateTimeOffset.UnixEpoch, null, [new PackageKey("server", "key")]);
            NodeSignedContent nodeSignedContent = new(System.Convert.ToBase64String(Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String(packageKeyList)!)), new PackageSignature(NodeSignatureAlgorithm.EcdsaP256Sha256, "current", "value"));
            File.WriteAllText(path, Core.Convert.ToSystem_String(nodeSignedContent));

            using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync("node/releases/keys");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            NodeSignedContent? nodeSignedContent_Answer = Core.Convert.ToDiGi<NodeSignedContent>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(nodeSignedContent.Content, nodeSignedContent_Answer?.Content);
            Assert.Equal("current", nodeSignedContent_Answer?.Signature?.KeyId);
            Assert.Equal(7, Create.KeyListSignedContent(directory_Releases).KeyListSerial());

            Assert.Equal(0, new NodeSignedContent("no Base64", nodeSignedContent.Signature).KeyListSerial());
            Assert.Equal(0, new NodeSignedContent(System.Convert.ToBase64String([1, 2, 3]), nodeSignedContent.Signature).KeyListSerial());

            foreach (string text in new[] { "{", "{}", "[]" })
            {
                File.WriteAllText(path, text);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, await StatusAsync(httpClient, "keys"));
                Assert.Equal(0, Create.KeyListSignedContent(directory_Releases).KeyListSerial());
            }
        }

        private static async Task<WebApplication> ReleaseApplicationAsync(string directory)
        {
            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            webApplicationBuilder.Services.AddSingleton(new NodeServiceState(directory));
            await webApplicationBuilder.Services.InitializeAsync();
            webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(NodeReleaseController).Assembly);

            WebApplication result = webApplicationBuilder.Build();
            result.MapControllers();
            await result.StartAsync();

            return result;
        }

        private static async Task<HttpStatusCode> StatusAsync(HttpClient httpClient, string name)
        {
            using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"node/releases/{name}");
            return httpResponseMessage.StatusCode;
        }
    }
}
