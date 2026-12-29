using DiGi.EPW.Classes;
using DiGi.GIS.PostgreSQL.Solar.Compute;
using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Enums;
using DiGi.GIS.PostgreSQL.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.GIS.PostgreSQL.UI.Classes;
using DiGi.GIS.WebAPI;
using DiGi.GIS.WebAPI.Classes;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BuildingModel = DiGi.Analytical.Building.Classes.BuildingModel;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies a whole run of <see cref="WebAPIBuildingSolarRadiationSolveTask"/> against a GIS Web API held in memory, which stores a result under the key of the table, <c>(county_id, building_model_id, radius, solver_version)</c> (DiGi.GIS.PostgreSQL.UI#80).
        /// <para>One county part holds R0, a stored model, and M, a centroid without one, at radii 0 and 50 m. The results sent are those of the solve entry over the same tile, byte for byte, and the counts are the entry's too, so the task adds no compute of its own. The token is within its renewal margin when the run starts, so the write carries the renewed one.</para>
        /// <para>A second run that does not skip stored results sends the same ones again and they replace the rows; a third that skips them sends nothing.</para>
        /// </summary>
        [MediumFact]
        public async Task WebAPIBuildingSolarRadiationSolveTask_Run()
        {
            string? path_EPWFile = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "POL_MZ_Warszawa-Chopina.Intl.AP.123750_IMGW.epw");
            string? path_BuildingModel = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "BuildingModel_ValidGeometry.json");
            Assert.NotNull(path_EPWFile);
            Assert.NotNull(path_BuildingModel);

            EPWFile? ePWFile = EPW.Modify.Read(path_EPWFile);
            BuildingModel? buildingModel = Core.Convert.ToDiGi<BuildingModel>(await File.ReadAllTextAsync(path_BuildingModel))?.FirstOrDefault();
            Assert.NotNull(ePWFile);
            Assert.NotNull(buildingModel);
            Assert.True(GIS.Analytical.Modify.UpdateBuildingInformation(buildingModel));
            Assert.True(buildingModel.SetValue(GIS.Analytical.Enums.BuildingModelParameter.Reference, "R0", new Core.Parameter.Classes.SetValueSettings(true, false)));

            Point3D? point3D = buildingModel.GetBoundingBox()?.GetCentroid();
            Assert.NotNull(point3D);

            string json_EPWFile = Core.Convert.ToSystem_String((Core.Interfaces.ISerializableObject)ePWFile)!;
            string json_BuildingModels = Core.Convert.ToSystem_String(new List<BuildingModel>() { buildingModel })!;
            string json_Locations = Core.Convert.ToSystem_String(new List<EPWFileLocationResult>() { new(7, point3D.X, point3D.Y) })!;
            string json_Counties = Core.Convert.ToSystem_String(new List<AdministrativeAreal2DReference>() { new() { Id = 5, AdministrativeArealType = AdministrativeArealType.County } })!;
            string json_Centroids = new List<Building2DCentroid>()
            {
                new() { Reference = "R0", CountyId = 5, X = point3D.X, Y = point3D.Y },
                new() { Reference = "M", CountyId = 5, X = point3D.X + 30, Y = point3D.Y }
            }.ToSystem_JsonObject()!.ToJsonString();

            // What the entry gives for the tile the engine makes of these reads.
            BuildingModel buildingModel_Read = Core.Convert.ToDiGi<BuildingModel>(json_BuildingModels)!.Single();
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(5, [new BuildingSolarRadiationTileBuilding("R0", buildingModel_Read, 7, null), new BuildingSolarRadiationTileBuilding("M", null, null, null)], [buildingModel_Read]);
            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(Core.Convert.ToDiGi<EPWFile>(json_EPWFile)!.Single(), new BuildingSolarRadiationSolveOptions() { Radii = [0, 50] });
            Assert.NotNull(buildingSolarRadiationTileResult);
            Assert.Equal(2, buildingSolarRadiationTileResult.SolvedCount);
            Assert.Equal(2, buildingSolarRadiationTileResult.NotSolvableCount);
            List<string> expected = [.. buildingSolarRadiationTileResult.GetBuildingSolarRadiationResults(false)!.Select(x => Core.Convert.ToSystem_String(x)!)];

            string tokenString_Due = SessionToken(DateTimeOffset.UtcNow.AddMinutes(1));
            string tokenString_New = SessionToken(DateTimeOffset.UtcNow.AddHours(1), "new");

            Lock @lock = new();
            Dictionary<(int CountyId, long BuildingModelId, double Radius, int SolverVersion), BuildingSolarRadiationResult> stored = [];

            HttpResponseMessage Answer(string method, string pathAndQuery, string? body)
            {
                string path = pathAndQuery.Split('?')[0].ToLowerInvariant();
                switch (path)
                {
                    case "/user/session/refresh":
                        return Response(HttpStatusCode.OK, "{\"token\":\"" + tokenString_New + "\"}");

                    case "/gis/epwfile/locations":
                        return Response(HttpStatusCode.OK, json_Locations);

                    case "/gis/epwfile/itembyid":
                        return pathAndQuery.EndsWith("id=7", StringComparison.OrdinalIgnoreCase) ? Response(HttpStatusCode.OK, json_EPWFile) : new HttpResponseMessage(HttpStatusCode.NotFound);

                    case "/gis/building2d/centroidsbycountyid":
                        return Response(HttpStatusCode.OK, json_Centroids);

                    case "/gis/buildingmodel/itemsbyreferences":
                    case "/gis/buildingmodel/itemsbycircle":
                        return Response(HttpStatusCode.OK, json_BuildingModels);

                    case "/gis/buildingsolarradiation/referencesbycountyid":
                        double radius = double.Parse(pathAndQuery.Split('?', '&').Single(x => x.StartsWith("radius=", StringComparison.OrdinalIgnoreCase)).Split('=')[1], CultureInfo.InvariantCulture);
                        lock (@lock)
                        {
                            return Response(HttpStatusCode.OK, "[" + string.Join(",", stored.Where(x => x.Key.Radius == radius).Select(x => "\"" + x.Value.Reference + "\"")) + "]");
                        }

                    case "/gis/buildingsolarradiation/setsolarradiations" when method == "POST":
                        List<BuildingSolarRadiationResult> buildingSolarRadiationResults = Core.Convert.ToDiGi<BuildingSolarRadiationResult>(body)!;
                        lock (@lock)
                        {
                            foreach (BuildingSolarRadiationResult buildingSolarRadiationResult in buildingSolarRadiationResults)
                            {
                                stored[(buildingSolarRadiationResult.CountyId, buildingSolarRadiationResult.BuildingModelId, buildingSolarRadiationResult.Radius, buildingSolarRadiationResult.SolverVersion)] = buildingSolarRadiationResult;
                            }
                        }

                        return Response(HttpStatusCode.OK, buildingSolarRadiationResults.Count.ToString(CultureInfo.InvariantCulture));

                    default:
                        return pathAndQuery.Contains("administrativearealtype=", StringComparison.OrdinalIgnoreCase) ? Response(HttpStatusCode.OK, json_Counties) : new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }
            }

            foreach ((bool skipExisting, int solvedCount, int skippedExistingCount) in new[] { (true, 2, 0), (false, 2, 0), (true, 0, 2) })
            {
                using StoreHttpMessageHandler storeHttpMessageHandler = new(Answer);
                ServiceCollection serviceCollection = new();
                serviceCollection.AddHttpClient(WebAPI.Constants.Name.Client.GIS, x => x.BaseAddress = new Uri("https://localhost/")).ConfigurePrimaryHttpMessageHandler(() => storeHttpMessageHandler);
                using ServiceProvider serviceProvider = serviceCollection.BuildServiceProvider();

                ProbeWebAPIBuildingSolarRadiationSolveTask probeWebAPIBuildingSolarRadiationSolveTask = new(new GISWebAPIManager(serviceProvider.GetRequiredService<IHttpClientFactory>()))
                {
                    TokenString = tokenString_Due,
                    PostgreSQLBuildingSolarRadiationSolveOptions = new PostgreSQLBuildingSolarRadiationSolveOptions() { Radii = [0, 50], CountyIds = [5], SkipExisting = skipExisting }
                };

                Assert.True(await probeWebAPIBuildingSolarRadiationSolveTask.RunAsync());

                Assert.Equal(1, probeWebAPIBuildingSolarRadiationSolveTask.ProcessedCountyCount);
                Assert.Equal(0, probeWebAPIBuildingSolarRadiationSolveTask.FailedCountyCount);
                Assert.Equal(2, probeWebAPIBuildingSolarRadiationSolveTask.ProcessedBuildingCount);
                Assert.Equal(solvedCount, probeWebAPIBuildingSolarRadiationSolveTask.SolvedCount);
                Assert.Equal(skippedExistingCount, probeWebAPIBuildingSolarRadiationSolveTask.SkippedExistingCount);
                Assert.Equal(buildingSolarRadiationTileResult.NotSolvableCount, probeWebAPIBuildingSolarRadiationSolveTask.NotSolvableCount);
                Assert.Equal(buildingSolarRadiationTileResult.FailedCount, probeWebAPIBuildingSolarRadiationSolveTask.FailedCount);
                Assert.Equal(buildingSolarRadiationTileResult.OverCeilingCount, probeWebAPIBuildingSolarRadiationSolveTask.OverCeilingCount);
                Assert.Equal(tokenString_New, probeWebAPIBuildingSolarRadiationSolveTask.TokenString);

                List<SessionRequest> sessionRequests = [.. storeHttpMessageHandler.Requests.Where(x => x.Method == "POST" && x.PathAndQuery.Contains("/setsolarradiations?", StringComparison.OrdinalIgnoreCase))];
                if (solvedCount == 0)
                {
                    Assert.Empty(sessionRequests);
                }
                else
                {
                    SessionRequest sessionRequest = Assert.Single(sessionRequests);
                    Assert.Equal("Bearer " + tokenString_New, sessionRequest.Authorization);
                    Assert.Equal(expected, Core.Convert.ToDiGi<BuildingSolarRadiationResult>(sessionRequest.Body)!.Select(x => Core.Convert.ToSystem_String(x)!));
                }

                Assert.Equal(expected, stored.OrderBy(x => x.Key.Radius).Select(x => Core.Convert.ToSystem_String(x.Value)!));
            }
        }

        /// <summary>
        /// Answers every request from its method, path and query, and body, and records it.
        /// </summary>
        private sealed class StoreHttpMessageHandler : HttpMessageHandler
        {
            private readonly System.Collections.Concurrent.ConcurrentQueue<SessionRequest> requests = new();
            private readonly Func<string, string, string?, HttpResponseMessage> response;

            public StoreHttpMessageHandler(Func<string, string, string?, HttpResponseMessage> response)
            {
                this.response = response;
            }

            public List<SessionRequest> Requests => [.. requests];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string pathAndQuery = request.RequestUri?.PathAndQuery ?? string.Empty;
                string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                requests.Enqueue(new SessionRequest(request.Method.Method, pathAndQuery, request.Headers.Authorization?.ToString(), request.Content?.Headers.ContentLength, body));

                return response(request.Method.Method, pathAndQuery, body);
            }
        }
    }
}
