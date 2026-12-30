using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests through the real MVC pipeline that the result files of one workflow are downloaded as a single zip: the object list is named workflow-output-first 12 characters of the identifier, two files sharing a name are told apart, an expired file and one the account no longer holds are left out, a file the service no longer has is named in not-included.txt, and the answer is an attachment with X-Content-Type-Options: nosniff; a workflow that is not found or holds no file answers 404, a missing identifier answers 400, and an artifact that fails breaks the download off rather than keeping an incomplete zip.
        /// </summary>
        [Fact]
        public async Task NodesController_WorkflowResults()
        {
            Guid id = new("11111111-2222-4333-8444-555555555555");
            string sha256_A = new('a', 64);
            string sha256_B = new('b', 64);
            string sha256_C = new('c', 64);
            string sha256_D = new('d', 64);
            string sha256_E = new('e', 64);
            string sha256_F = new('f', 64);
            string workflowUri = Constants.Default.NodeUserWorkflowsUri + "/" + id.ToString("D");

            byte[] GZipBytes(string text)
            {
                using MemoryStream memoryStream = new();
                using (GZipStream gZipStream = new(memoryStream, CompressionMode.Compress, true))
                {
                    gZipStream.Write(Encoding.UTF8.GetBytes(text));
                }

                return memoryStream.ToArray();
            }

            string workflowJson_Files = """{"NodeWorkflow":{"Name":"solar.buildingradiation","Version":"1.0.2","CreatedAt":"2026-12-30T14:12:00+00:00"},"Outputs":[{"Name":"results","Sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","Pinned":false,"ExpiresAt":"2999-12-31T00:00:00+00:00"},{"Name":"county","Sha256":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","Pinned":true,"FileName":"County 1201.csv"},{"Name":"county","Sha256":"cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","Pinned":true,"FileName":"County 1201.csv"},{"Name":"expired","Sha256":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd","Pinned":false,"ExpiresAt":"2001-01-01T00:00:00+00:00"},{"Name":"nopinned","Sha256":"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"},{"Name":"gone","Sha256":"ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff","Pinned":true,"FileName":"gone.csv"}]}""";
            string workflowJson = workflowJson_Files;
            string artifactText = "artifact-content";
            HttpStatusCode artifactStatusCode = HttpStatusCode.OK;

            UserServiceStub userServiceStub = new((httpRequestMessage, body) =>
            {
                string? requestUri = httpRequestMessage.RequestUri?.ToString();
                if (requestUri == workflowUri)
                {
                    return UserServiceJson(HttpStatusCode.OK, workflowJson);
                }

                if (requestUri == Constants.Default.NodeUserArtifactsUri + "/" + sha256_F)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                if (requestUri == Constants.Default.NodeUserArtifactsUri + "/" + sha256_A || requestUri == Constants.Default.NodeUserArtifactsUri + "/" + sha256_B || requestUri == Constants.Default.NodeUserArtifactsUri + "/" + sha256_C)
                {
                    HttpResponseMessage result = new(artifactStatusCode) { Content = new ByteArrayContent(GZipBytes(artifactText)) };
                    result.Content.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
                    return result;
                }

                throw new InvalidOperationException("The service was asked for an address it should not answer: " + requestUri);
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

            using (HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"user/nodes/workflows/results?id={id}"))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                Assert.Equal("application/zip", httpResponseMessage.Content.Headers.ContentType?.MediaType);
                Assert.Equal("attachment", httpResponseMessage.Content.Headers.ContentDisposition?.DispositionType);
                Assert.Equal("solar.buildingradiation-1.0.2-20261230-1412-results.zip", httpResponseMessage.Content.Headers.ContentDisposition?.FileName);
                Assert.Equal(["nosniff"], httpResponseMessage.Headers.GetValues("X-Content-Type-Options"));

                byte[] bytes = await httpResponseMessage.Content.ReadAsByteArrayAsync();
                using MemoryStream memoryStream = new(bytes);
                using ZipArchive zipArchive = new(memoryStream, ZipArchiveMode.Read, true);
                Assert.Equal(
                    [
                        "solar.buildingradiation-results-aaaaaaaaaaaa.json",
                        "County 1201.csv",
                        "County 1201 (2).csv",
                        "not-included.txt"
                    ],
                    zipArchive.Entries.Select(x => x.FullName));
                Assert.Equal(artifactText, await ReadEntryAsync(zipArchive, "solar.buildingradiation-results-aaaaaaaaaaaa.json"));
                Assert.Equal(artifactText, await ReadEntryAsync(zipArchive, "County 1201.csv"));
                Assert.Equal(artifactText, await ReadEntryAsync(zipArchive, "County 1201 (2).csv"));
                Assert.Contains("gone.csv", await ReadEntryAsync(zipArchive, "not-included.txt"));
            }

            Assert.DoesNotContain(userServiceStub.Requests, x => x.RequestUri?.ToString() == Constants.Default.NodeUserArtifactsUri + "/" + sha256_D);
            Assert.DoesNotContain(userServiceStub.Requests, x => x.RequestUri?.ToString() == Constants.Default.NodeUserArtifactsUri + "/" + sha256_E);
            Assert.All(userServiceStub.Requests, x => Assert.Equal("Bearer good-token", x.Authorization));

            workflowJson = """{"NodeWorkflow":{"Name":"solar.buildingradiation","Version":"1.0.2","CreatedAt":"2026-12-30T14:12:00+00:00"},"Outputs":[]}""";
            using (HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"user/nodes/workflows/results?id={id}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
            }

            workflowJson = """{"NodeWorkflow":{"Name":"solar.buildingradiation","Version":"1.0.2","CreatedAt":"2026-12-30T14:12:00+00:00"},"Outputs":null}""";
            using (HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"user/nodes/workflows/results?id={id}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
            }

            using (HttpResponseMessage httpResponseMessage = await httpClient.GetAsync("user/nodes/workflows/results"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage.StatusCode);
            }

            workflowJson = workflowJson_Files;
            artifactStatusCode = HttpStatusCode.ServiceUnavailable;
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"user/nodes/workflows/results?id={id}");
                await httpResponseMessage.Content.ReadAsByteArrayAsync();
            });

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests the name of a result file: the file name the script gave it wins, without it the name is the workflow, the output and the first 12 characters of the identifier followed by .json, a character a file name may not hold becomes an underscore, and a null output reads result.
        /// </summary>
        [Fact]
        public void Query_ResultFileName()
        {
            string sha256 = new('a', 64);

            Assert.Equal("County 1201.csv", Query.ResultFileName("solar.buildingradiation", "county", sha256, "County 1201.csv"));
            Assert.Equal("solar.buildingradiation-results-aaaaaaaaaaaa.json", Query.ResultFileName("solar.buildingradiation", "results", sha256));
            Assert.Equal("solar.buildingradiation-results-aaaaa.json", Query.ResultFileName("solar.buildingradiation", "results", new string('a', 5)));
            Assert.Equal("solar_building_radiation-result-aaaaaaaaaaaa.json", Query.ResultFileName("solar/building\u0001radiation", " ", sha256));
            Assert.Equal("__________.csv", Query.ResultFileName(null, null, sha256, "\\/:*?\"<>|\t.csv"));
            Assert.Equal("result-aaaaaaaaaaaa.json", Query.ResultFileName(null, null, sha256));
        }

        /// <summary>
        /// Tests the name a single result file is saved under: the name the Nodes tab lists it by, with <c>.gz</c> after it because the file stays packed; a name that holds a character a file name may not hold, or that is too long, answers 400 and asks the service for nothing.
        /// </summary>
        [Fact]
        public async Task NodesController_ArtifactName()
        {
            string sha256 = new('a', 64);
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) });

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

            using (HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"user/nodes/artifacts?sha256={sha256}&name=solar-results-aaaaaaaaaaaa.json"))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                Assert.Equal("solar-results-aaaaaaaaaaaa.json.gz", httpResponseMessage.Content.Headers.ContentDisposition?.FileNameStar);
            }

            foreach (string name in new[] { "..%2Fresults.json", "results%0D%0A.json", new string('a', 256) })
            {
                using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync($"user/nodes/artifacts?sha256={sha256}&name={name}");
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage.StatusCode);
            }

            Assert.Single(userServiceStub.Requests);

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Tests the read of the counties a job names by identifier: the identifiers go to the public area service in one POST, without the token of the account; no identifier, or more than 200, answers 400 and a signed-out visitor 401, and none of them asks the service for anything.
        /// </summary>
        [Fact]
        public async Task NodesController_CountiesByIds()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "[]"));

            Assert.Equal("[]", Assert.IsType<ContentResult>(await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetCountiesByIdsAsync([78249, 1201])).Content);

            (HttpMethod method, Uri? requestUri, string? authorization, string? body) = Assert.Single(userServiceStub.Requests);
            Assert.Equal(HttpMethod.Post, method);
            Assert.Equal(Constants.Default.AdministrativeAreal2DReferencesByIdsUri, requestUri?.ToString());
            Assert.Null(authorization);
            Assert.Equal("[78249,1201]", body);

            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetCountiesByIdsAsync([])));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetCountiesByIdsAsync([.. Enumerable.Range(1, 201)])));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub, HttpContext_User(null)).GetCountiesByIdsAsync([1])));
            Assert.Single(userServiceStub.Requests);
        }

        private static async Task<string> ReadEntryAsync(ZipArchive zipArchive, string entryName)
        {
            ZipArchiveEntry zipArchiveEntry = zipArchive.GetEntry(entryName) ?? throw new InvalidOperationException("The zip holds no entry " + entryName);
            using Stream stream = zipArchiveEntry.Open();
            using StreamReader streamReader = new(stream, Encoding.UTF8, true, 1024, true);
            return await streamReader.ReadToEndAsync();
        }
    }
}