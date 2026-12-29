using DiGi.GIS.WebAPI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        private const string queueAndAnalyzeKey = "test-mock-key";

        /// <summary>
        /// Verifies that the claim and the acknowledgment of the orthophoto queue answer 401 without the access key and with a wrong one, before any parameter or store check runs (DiGi.GIS.WebAPI#111).
        /// </summary>
        [Fact]
        public async Task OrtoDatasController_Queue_WithoutKey_AnswersUnauthorized()
        {
            string path = QueueAndAnalyzeConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                OrtoDatasController ortoDatasController = CreateQueueOrtoDatasController(gISWebAPIConfigurationFileWatcher);

                Assert.IsType<UnauthorizedResult>(await ortoDatasController.NextBuilding2DReferencesAsync());
                Assert.IsType<UnauthorizedResult>(await ortoDatasController.NextBuilding2DReferencesAsync(key: "wrong-key"));
                Assert.IsType<UnauthorizedResult>(await ortoDatasController.NextBuilding2DReferencesAsync(0));

                Assert.IsType<UnauthorizedResult>(await ortoDatasController.AcknowledgeBuilding2DReferencesAsync([1]));
                Assert.IsType<UnauthorizedResult>(await ortoDatasController.AcknowledgeBuilding2DReferencesAsync([1], "wrong-key"));
                Assert.IsType<UnauthorizedResult>(await ortoDatasController.AcknowledgeBuilding2DReferencesAsync(null));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        /// <summary>
        /// Verifies that the right access key passes the queue gate: the calls reach the parameter checks that follow it (DiGi.GIS.WebAPI#111).
        /// </summary>
        [Fact]
        public async Task OrtoDatasController_Queue_WithKey_PassesGate()
        {
            string path = QueueAndAnalyzeConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                OrtoDatasController ortoDatasController = CreateQueueOrtoDatasController(gISWebAPIConfigurationFileWatcher);

                Assert.IsType<BadRequestObjectResult>(await ortoDatasController.NextBuilding2DReferencesAsync(0, key: queueAndAnalyzeKey));
                Assert.IsType<BadRequestObjectResult>(await ortoDatasController.AcknowledgeBuilding2DReferencesAsync(null, queueAndAnalyzeKey));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        /// <summary>
        /// Verifies that every read taking <c>analyze</c> answers 401 when it is set without the access key, stays public when it is not set, and passes the gate with the right key (DiGi.GIS.WebAPI#111).
        /// <para>The converters carry no connection data, so a call past the gate never reaches a database.</para>
        /// </summary>
        [Fact]
        public async Task Analyze_RequiresKey()
        {
            string path = QueueAndAnalyzeConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);

                PostgreSQL.Classes.AdministrativeAreal2DPostgreSQLConverter administrativeAreal2DPostgreSQLConverter = new(null);
                PostgreSQL.Classes.Building2DPostgreSQLConverter building2DPostgreSQLConverter = new(null);
                PostgreSQL.Classes.BuildingDataPostgreSQLConverter buildingDataPostgreSQLConverter = new(null);

                OrtoDatasController ortoDatasController = CreateQueueOrtoDatasController(gISWebAPIConfigurationFileWatcher);

                BuildingController buildingController = new(gISWebAPIConfigurationFileWatcher, new PostgreSQL.Classes.BuildingPostgreSQLConverter(null), building2DPostgreSQLConverter, administrativeAreal2DPostgreSQLConverter);
                buildingController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                BuildingDataController buildingDataController = new(gISWebAPIConfigurationFileWatcher, buildingDataPostgreSQLConverter, building2DPostgreSQLConverter, administrativeAreal2DPostgreSQLConverter, new PostgreSQL.Classes.AddressPointPostgreSQLConverter(null));
                buildingDataController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                TerrainController terrainController = new(new PostgreSQL.Classes.TerrainPointPostgreSQLConverter(null), administrativeAreal2DPostgreSQLConverter, gISWebAPIConfigurationFileWatcher);
                terrainController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                YearBuiltDataController yearBuiltDataController = new(gISWebAPIConfigurationFileWatcher, new PostgreSQL.Classes.YearBuiltDataPostgreSQLConverter(null), building2DPostgreSQLConverter, administrativeAreal2DPostgreSQLConverter, buildingDataPostgreSQLConverter);
                yearBuiltDataController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

                foreach (string? key in new string?[] { null, "wrong-key" })
                {
                    Assert.IsType<UnauthorizedResult>(await ortoDatasController.GetEstimatedCoverageFactorsAsync([1], true, key: key));
                    Assert.IsType<UnauthorizedResult>(await ortoDatasController.GetCountByCountyIdAsync(1, true, true, key: key));
                    Assert.IsType<UnauthorizedResult>(await buildingController.GetCountAsync(1, true, true, key: key));
                    Assert.IsType<UnauthorizedResult>(await buildingDataController.GetCountByCountyIdAsync(1, true, true, key: key));
                    Assert.IsType<UnauthorizedResult>(await terrainController.GetCountByCountyIdAsync(1, true, true, key: key));
                    Assert.IsType<UnauthorizedResult>(await yearBuiltDataController.GetCountByCountyIdAsync(1, true, true, key: key));
                }

                Assert.IsNotType<UnauthorizedResult>(await ortoDatasController.GetEstimatedCoverageFactorsAsync([1], null));
                Assert.IsNotType<UnauthorizedResult>(await ortoDatasController.GetEstimatedCoverageFactorsAsync([1], false));
                Assert.IsNotType<UnauthorizedResult>(await ortoDatasController.GetCountByCountyIdAsync(1, true));
                Assert.IsNotType<UnauthorizedResult>(await buildingController.GetCountAsync(1, true));
                Assert.IsNotType<UnauthorizedResult>(await buildingDataController.GetCountByCountyIdAsync(1, true));
                Assert.IsNotType<UnauthorizedResult>(await terrainController.GetCountByCountyIdAsync(1, true));
                Assert.IsNotType<UnauthorizedResult>(await yearBuiltDataController.GetCountByCountyIdAsync(1, true));

                Assert.IsNotType<UnauthorizedResult>(await ortoDatasController.GetEstimatedCoverageFactorsAsync([1], true, key: queueAndAnalyzeKey));
                Assert.IsNotType<UnauthorizedResult>(await ortoDatasController.GetCountByCountyIdAsync(1, true, true, key: queueAndAnalyzeKey));
                Assert.IsNotType<UnauthorizedResult>(await buildingController.GetCountAsync(1, true, true, key: queueAndAnalyzeKey));
                Assert.IsNotType<UnauthorizedResult>(await buildingDataController.GetCountByCountyIdAsync(1, true, true, key: queueAndAnalyzeKey));
                Assert.IsNotType<UnauthorizedResult>(await terrainController.GetCountByCountyIdAsync(1, true, true, key: queueAndAnalyzeKey));
                Assert.IsNotType<UnauthorizedResult>(await yearBuiltDataController.GetCountByCountyIdAsync(1, true, true, key: queueAndAnalyzeKey));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        /// <summary>
        /// Verifies that the clients the download task creates for the two queue actions carry the access key, which is what keeps the task working once the actions require it (DiGi.GIS.WebAPI#111).
        /// </summary>
        [Fact]
        public void GISWebAPIManager_Queue_SendsKeyHeader()
        {
            ServiceCollection serviceCollection = new();
            serviceCollection.AddHttpClient(Constants.Name.Client.GIS);
            using ServiceProvider serviceProvider = serviceCollection.BuildServiceProvider();
            GISWebAPIManager gISWebAPIManager = new(serviceProvider.GetRequiredService<IHttpClientFactory>(), queueAndAnalyzeKey);

            foreach (string methodName in new string[] { nameof(OrtoDatasController.NextBuilding2DReferencesAsync), nameof(OrtoDatasController.AcknowledgeBuilding2DReferencesAsync) })
            {
                HttpClient? httpClient = gISWebAPIManager.CreateHttpClient<OrtoDatasController>(methodName, out string? _);
                Assert.NotNull(httpClient);
                Assert.Equal(queueAndAnalyzeKey, Assert.Single(httpClient.DefaultRequestHeaders.GetValues("key")));
            }
        }

        /// <summary>
        /// Drives real requests through the MVC pipeline: the access key binds from the <c>key</c> request header, and from nowhere else, on the queue actions (DiGi.GIS.WebAPI#111).
        /// <para>A direct call skips model binding, where a wrong binding source would be a permanent 401 no other fact sees. The converters carry no connection data, so a request past the gate stops at the empty id collection.</para>
        /// </summary>
        [Fact]
        public async Task OrtoDatasController_Queue_KeyBindsFromHeader()
        {
            string path = QueueAndAnalyzeConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);

                using IHost host = await new HostBuilder()
                    .ConfigureWebHost(webHostBuilder =>
                    {
                        webHostBuilder.UseTestServer();
                        webHostBuilder.ConfigureServices(serviceCollection =>
                        {
                            serviceCollection.AddControllers().AddApplicationPart(typeof(OrtoDatasController).Assembly);
                            serviceCollection.AddSingleton(gISWebAPIConfigurationFileWatcher);
                            serviceCollection.AddSingleton(new PostgreSQL.Classes.OrtoDatasPostgreSQLConverter(null));
                            serviceCollection.AddSingleton(new PostgreSQL.Classes.Building2DPostgreSQLConverter(null));
                            serviceCollection.AddSingleton(new PostgreSQL.Classes.AdministrativeAreal2DPostgreSQLConverter(null));
                        });
                        webHostBuilder.Configure(webApplication =>
                        {
                            webApplication.UseRouting();
                            webApplication.UseEndpoints(endpoints => endpoints.MapControllers());
                        });
                    })
                    .StartAsync();

                HttpClient httpClient = host.GetTestClient();

                Assert.Equal(HttpStatusCode.Unauthorized, await QueueAcknowledgeStatusCodeAsync(httpClient, string.Empty, null));
                Assert.Equal(HttpStatusCode.Unauthorized, await QueueAcknowledgeStatusCodeAsync(httpClient, $"?key={queueAndAnalyzeKey}", null));
                Assert.Equal(HttpStatusCode.BadRequest, await QueueAcknowledgeStatusCodeAsync(httpClient, string.Empty, queueAndAnalyzeKey));

                using HttpResponseMessage httpResponseMessage = await httpClient.PostAsync("/gis/ortodatas/nextbuilding2dreferences", null);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        private static async Task<HttpStatusCode> QueueAcknowledgeStatusCodeAsync(HttpClient httpClient, string query, string? key)
        {
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, $"/gis/ortodatas/acknowledgebuilding2dreferences{query}")
            {
                Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
            };

            if (key is not null)
            {
                httpRequestMessage.Headers.Add("key", key);
            }

            using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);

            return httpResponseMessage.StatusCode;
        }

        private static OrtoDatasController CreateQueueOrtoDatasController(GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher)
        {
            OrtoDatasController result = new(gISWebAPIConfigurationFileWatcher, new PostgreSQL.Classes.OrtoDatasPostgreSQLConverter(null), new PostgreSQL.Classes.Building2DPostgreSQLConverter(null), new PostgreSQL.Classes.AdministrativeAreal2DPostgreSQLConverter(null));
            result.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            return result;
        }

        private static string QueueAndAnalyzeConfigurationFilePath()
        {
            string? directory = Core.xUnit.Query.ReportsDirectory(System.Reflection.Assembly.GetExecutingAssembly());
            Assert.NotNull(directory);

            string result = System.IO.Path.Combine(directory, $"QueueAndAnalyze_{System.Guid.NewGuid():N}.conf");

            System.IO.File.WriteAllLines(result,
            [
                $"{nameof(GISWebAPIConfigurationFileWatcher.Open)}=false",
                $"{nameof(GISWebAPIConfigurationFileWatcher.Enabled)}=true",
                $"{nameof(GISWebAPIConfigurationFileWatcher.Key)}={queueAndAnalyzeKey}",
            ]);

            return result;
        }
    }
}
