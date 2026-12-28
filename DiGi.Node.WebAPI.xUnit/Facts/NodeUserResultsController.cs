using DiGi.GIS.PostgreSQL;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.GIS.PostgreSQL.Solar.Enums;
using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.WebAPI.Classes;
using DiGi.PostgreSQL.Classes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SolarFacts = DiGi.GIS.PostgreSQL.Solar.xUnit.Facts;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a comparison is kept for an hour and no longer (25 §4.3).
        /// </summary>
        [Fact]
        public void NodeResultOverviewCache_KeptForAnHour()
        {
            TestTimeProvider testTimeProvider = new(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));
            NodeResultOverviewCache nodeResultOverviewCache = new(testTimeProvider);
            DateTimeOffset dateTimeOffset = testTimeProvider.UtcNow;
            Assert.True(nodeResultOverviewCache.Set(1, "a", [], 0));

            testTimeProvider.UtcNow = dateTimeOffset.AddMinutes(59);
            Assert.True(nodeResultOverviewCache.TryGet("a", out _, out DateTimeOffset computedAt));
            Assert.Equal(dateTimeOffset, computedAt);
            Assert.False(nodeResultOverviewCache.TryGet("b", out _, out _));

            testTimeProvider.UtcNow = dateTimeOffset.AddHours(1);
            Assert.False(nodeResultOverviewCache.TryGet("a", out _, out _));
        }

        /// <summary>
        /// Verifies that stored results end every comparison of their county part and of no other, also of one whose id starts with the same digits, and that a comparison that ran meanwhile is not kept while the next one is (25 §4.3).
        /// </summary>
        [Fact]
        public void NodeResultOverviewCache_ForgottenByStore()
        {
            NodeResultOverviewCache nodeResultOverviewCache = new(new TestTimeProvider(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero)));
            Assert.True(nodeResultOverviewCache.Set(1, "1/0/400", [], nodeResultOverviewCache.StoreCount(1)));
            Assert.True(nodeResultOverviewCache.Set(1, "1/0,50/400", [], nodeResultOverviewCache.StoreCount(1)));
            Assert.True(nodeResultOverviewCache.Set(12, "12/0/400", [], nodeResultOverviewCache.StoreCount(12)));
            long storeCount_Running = nodeResultOverviewCache.StoreCount(1);
            long storeCount_Running_Other = nodeResultOverviewCache.StoreCount(12);

            nodeResultOverviewCache.Forget(1);

            Assert.False(nodeResultOverviewCache.TryGet("1/0/400", out _, out _));
            Assert.False(nodeResultOverviewCache.TryGet("1/0,50/400", out _, out _));
            Assert.True(nodeResultOverviewCache.TryGet("12/0/400", out _, out _));

            Assert.False(nodeResultOverviewCache.Set(1, "1/0/400", [], storeCount_Running));
            Assert.False(nodeResultOverviewCache.TryGet("1/0/400", out _, out _));
            Assert.True(nodeResultOverviewCache.Set(12, "12/0,50/400", [], storeCount_Running_Other));

            Assert.True(nodeResultOverviewCache.Set(1, "1/0/400", [], nodeResultOverviewCache.StoreCount(1)));
            Assert.True(nodeResultOverviewCache.TryGet("1/0/400", out _, out _));
        }

        /// <summary>
        /// Verifies that a building counts once, by the radius that needs the most: missing before changed, changed before unknown age (25 §4.3).
        /// </summary>
        [Fact]
        public void NodeResultOverview_CountsEachBuildingOnce()
        {
            Dictionary<string, Dictionary<double, BuildingSolarRadiationState>> states = new()
            {
                ["a"] = new() { [0] = BuildingSolarRadiationState.UpToDate, [50] = BuildingSolarRadiationState.UpToDate },
                ["b"] = new() { [0] = BuildingSolarRadiationState.UpToDate, [50] = BuildingSolarRadiationState.UnknownAge },
                ["c"] = new() { [0] = BuildingSolarRadiationState.UnknownAge, [50] = BuildingSolarRadiationState.Changed },
                ["d"] = new() { [0] = BuildingSolarRadiationState.Changed, [50] = BuildingSolarRadiationState.Missing },
                ["e"] = new() { [0] = BuildingSolarRadiationState.UpToDate, [50] = BuildingSolarRadiationState.Missing },
            };
            DateTimeOffset dateTimeOffset = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

            NodeResultOverview? nodeResultOverview = Create.NodeResultOverview(5, states, dateTimeOffset, true);

            Assert.NotNull(nodeResultOverview);
            NodeResultOverview nodeResultOverview_Read = Assert.Single(Core.Convert.ToDiGi<NodeResultOverview>(Core.Convert.ToSystem_String(nodeResultOverview)!)!);
            Assert.Equal((5, 1, 1, 1, 2), (nodeResultOverview_Read.CountyId, nodeResultOverview_Read.UpToDateCount, nodeResultOverview_Read.UnknownAgeCount, nodeResultOverview_Read.ChangedCount, nodeResultOverview_Read.MissingCount));
            Assert.Equal((dateTimeOffset, true), (nodeResultOverview_Read.ComputedAt, nodeResultOverview_Read.IsSharedDataWriter));
            Assert.Null(Create.NodeResultOverview(5, null, dateTimeOffset, true));
        }

        /// <summary>
        /// Proves what is told as out of date on the test databases (DiGi.Node#23), with the results the solve of the tray stores: a building imported again with the same data marks nothing; a changed or removed neighbour marks only the buildings in whose radius it stands, and only at that radius; a changed building marks itself and those; a result without a hash has unknown age and is not changed. The tile step takes by the selection what the comparison says, and the route answers 202 until the comparison is made, then keeps it for every account, until results of the county part are stored; one that runs meanwhile is made again.
        /// <para>Medium test: runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserResultsController_Overview()
        {
            (ConnectionData connectionData_Main, ConnectionData connectionData_Storage) = GISTestConnectionDatas();

            foreach (string directory in new[] { workflowsDirectory, artifactsDirectory })
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }

            Directory.CreateDirectory(workflowsDirectory);

            // The tile step of the workflow that ships, so its bindings are those a run uses.
            NodeWorkflow nodeWorkflow_Solar = Assert.Single(Core.Convert.ToDiGi<NodeWorkflow>(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Definitions", "solar.buildingradiation.json")))!);
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            WriteWorkflowDefinition("overview.json", eCDsa, new NodeWorkflow("overview", "1.0.0", nodeWorkflow_Solar.ParametersJson, [nodeWorkflow_Solar.Steps!.Single(x => x.Id == "tiles")], null));

            Building2DPostgreSQLConverter building2DPostgreSQLConverter = new(connectionData_Main);
            BuildingModelPostgreSQLConverter buildingModelPostgreSQLConverter = new(connectionData_Storage, DiGi.Analytical.Building.Enums.BuildingModelDetailLevel.Component);
            BuildingSolarRadiationPostgreSQLConverter buildingSolarRadiationPostgreSQLConverter = new(connectionData_Storage);
            EPWFilePostgreSQLConverter ePWFilePostgreSQLConverter = new(connectionData_Main);
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(false, null, [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))]), action_Services: x =>
            {
                x.AddSingleton(building2DPostgreSQLConverter);
                x.AddSingleton(buildingModelPostgreSQLConverter);
                x.AddSingleton(buildingSolarRadiationPostgreSQLConverter);
                x.AddSingleton(ePWFilePostgreSQLConverter);
            });
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");
            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Other = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            try
            {
                GISScratch gISScratch_Stored = await SeedGISScratchAsync(connectionData_Main, connectionData_Storage);
                NodeBuildingTilesServerStep nodeBuildingTilesServerStep = TilesStep(nodeWebAPIHost, gISScratch_Stored);
                int countyId = gISScratch_Stored.CountyId_A;

                // Nothing is stored yet.
                Assert.Equal("M=Missing,Missing R0=Missing,Missing R1=Missing,Missing R2=Missing,Missing", await StatesAsync());

                await SolveAsync();

                // The count before a run does not read a model, so without a comparison it takes all that carry a hash.
                Assert.Equal(4L, await CountAsync("\"selection\":2"));
                Assert.Equal("M=Missing,Missing R0=UpToDate,UpToDate R1=UpToDate,UpToDate R2=UpToDate,UpToDate", await StatesAsync());

                // How much is read at once changes nothing.
                Assert.Equal(await StatesAsync(), await StatesAsync(50));
                Assert.Equal(await StatesAsync(), await StatesAsync(1000));

                // The route: 202 while the step waits, then the numbers, kept for every account.
                const string route = "node/user/results/overview";
                const string radii = "{\"radii\":[0,50]}";
                await AssertRefusedAsync(HttpStatusCode.Unauthorized, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}?workflow=overview&countyId={countyId}", null));
                await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}?workflow=unknown&countyId={countyId}", token));
                await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}?workflow=overview", token));
                await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}?workflow=overview&countyId={countyId}&parameters={Uri.EscapeDataString("{\"skipExisting\":true}")}", token));

                using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}?workflow=overview&countyId={countyId}&parameters={Uri.EscapeDataString(radii)}", token))
                {
                    Assert.Equal(HttpStatusCode.Accepted, httpResponseMessage.StatusCode);
                    Assert.NotNull(httpResponseMessage.Headers.RetryAfter);
                }

                NodeResultOverview nodeResultOverview = await OverviewAsync(token, radii);
                Assert.Equal((countyId, 3, 0, 1, 0, true), Numbers(nodeResultOverview));
                Assert.Equal(1L, await CountAsync("\"selection\":2"));

                // The same data imported again, the building and its neighbour.
                await StoreGISModelAsync(gISScratch_Stored, countyId, SolarFacts.SolarFixture_Box($"{gISScratch}-R0", 1, 1, 10, 10, 10));
                await StoreGISModelAsync(gISScratch_Stored, gISScratch_Stored.CountyId_B, SolarFacts.SolarFixture_Box($"{gISScratch}-B1", 15, -20, 10, 10, 30));
                Assert.Equal("M=Missing,Missing R0=UpToDate,UpToDate R1=UpToDate,UpToDate R2=UpToDate,UpToDate", await StatesAsync());

                // The neighbour is removed: those that had it within 50 m, and only at that radius.
                string text_B1 = $"county_id = {gISScratch_Stored.CountyId_B} AND reference = '{gISScratch}-B1'";
                await using (NpgsqlConnection npgsqlConnection_Main = await OpenGISAsync(connectionData_Main))
                {
                    await ExecuteAsync(npgsqlConnection_Main, $"CREATE TEMP TABLE removed AS SELECT county_id, reference, min_x, min_y, max_x, max_y, object FROM building_2d WHERE {text_B1}; DELETE FROM building_2d WHERE {text_B1};");
                    Assert.Equal("M=Missing,Missing R0=UpToDate,Changed R1=UpToDate,Changed R2=UpToDate,UpToDate", await StatesAsync());
                    await ExecuteAsync(npgsqlConnection_Main, "INSERT INTO building_2d (county_id, reference, min_x, min_y, max_x, max_y, object) SELECT * FROM removed;");
                }

                Assert.Equal("M=Missing,Missing R0=UpToDate,UpToDate R1=UpToDate,UpToDate R2=UpToDate,UpToDate", await StatesAsync());

                // R1 grows: itself at every radius, R0 only where R1 is within its radius.
                await StoreGISModelAsync(gISScratch_Stored, countyId, SolarFacts.SolarFixture_Box($"{gISScratch}-R1", 30, 1, 10, 10, 25));
                await using (NpgsqlConnection npgsqlConnection_Storage = await OpenGISAsync(connectionData_Storage))
                {
                    await ExecuteAsync(npgsqlConnection_Storage, $"UPDATE building_solar_radiation SET input_hash = NULL WHERE county_id = {countyId} AND reference = '{gISScratch}-R2';");
                }

                Assert.Equal("M=Missing,Missing R0=UpToDate,Changed R1=Changed,Changed R2=UnknownAge,UnknownAge", await StatesAsync());

                // What each selection takes.
                Assert.Equal("M=0,50", await TilesAsync("\"selection\":1"));
                Assert.Equal("M=0,50 R0=50 R1=0,50", await TilesAsync("\"selection\":2"));
                Assert.Equal("M=0,50 R0=50 R1=0,50 R2=0,50", await TilesAsync("\"selection\":2,\"includeUnknownAge\":true"));
                Assert.Equal("M=0,50 R0=0,50 R1=0,50 R2=0,50", await TilesAsync("\"selection\":3"));

                // The comparison made before is told for an hour, with its time, also to an account whose results stay private.
                NodeResultOverview nodeResultOverview_Kept = await OverviewAsync(token_Other, radii);
                Assert.Equal((countyId, 3, 0, 1, 0, true), Numbers(nodeResultOverview_Kept));
                Assert.Equal(nodeResultOverview.ComputedAt, nodeResultOverview_Kept.ComputedAt);
                nodeWebAPIHost.UserDirectory.UserIds_WithoutSharedData.Add(nodeUser.UserId);
                Assert.False((await OverviewAsync(token, radii)).IsSharedDataWriter);
                nodeWebAPIHost.UserDirectory.UserIds_WithoutSharedData.Clear();

                // Other radii are another comparison, made now.
                Assert.Equal((countyId, 0, 2, 1, 1, true), Numbers(await OverviewAsync(token, "{\"radii\":[50]}")));

                // Results of another county part change nothing here; those of this one end the comparison before its hour.
                NodeResultOverviewCache nodeResultOverviewCache = nodeWebAPIHost.Services.GetRequiredService<NodeResultOverviewCache>();
                nodeResultOverviewCache.Forget(gISScratch_Stored.CountyId_B);
                Assert.Equal(nodeResultOverview.ComputedAt, (await OverviewAsync(token, radii)).ComputedAt);
                nodeResultOverviewCache.Forget(countyId);
                Assert.Equal((countyId, 0, 2, 1, 1, true), Numbers(await OverviewAsync(token, radii)));

                // Results stored while a comparison runs: it is held at its first read, ends well and is not kept, and the next request makes another.
                nodeResultOverviewCache.Forget(countyId);
                string key = Create.NodeBuildingTilesParameters(ParametersJson("\"selection\":1"))!.NodeResultOverviewKey(countyId);
                NodeServerStepItem? nodeServerStepItem;
                await using (NpgsqlConnection npgsqlConnection_Main = await OpenGISAsync(connectionData_Main))
                await using (NpgsqlConnection npgsqlConnection_Watch = await OpenGISAsync(connectionData_Main))
                {
                    await using NpgsqlTransaction npgsqlTransaction = await npgsqlConnection_Main.BeginTransactionAsync();
                    await ExecuteAsync(npgsqlConnection_Main, "LOCK TABLE building_2d IN ACCESS EXCLUSIVE MODE;");
                    using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"{route}?workflow=overview&countyId={countyId}&parameters={Uri.EscapeDataString(radii)}", token))
                    {
                        Assert.Equal(HttpStatusCode.Accepted, httpResponseMessage.StatusCode);
                    }

                    nodeServerStepItem = nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>().Find($"{ServerStep.ResultOverview}/{nodeUser.UserId}/{key}", nodeUser.UserId);
                    Assert.NotNull(nodeServerStepItem);
                    await WaitForAsync(npgsqlConnection_Watch, $"SELECT count(*) > 0 FROM pg_stat_activity WHERE {npgsqlConnection_Main.ProcessID} = ANY(pg_blocking_pids(pid))", "True");
                    nodeResultOverviewCache.Forget(countyId);
                    await npgsqlTransaction.RollbackAsync();
                }

                Assert.IsType<OkResult>(await nodeServerStepItem!.Completion.Task.WaitAsync(TimeSpan.FromSeconds(60)));
                Assert.False(nodeResultOverviewCache.TryGet(key, out _, out _));
                Assert.Equal((countyId, 0, 2, 1, 1, true), Numbers(await OverviewAsync(token, radii)));
                Assert.True(nodeResultOverviewCache.TryGet(key, out _, out _));

                async Task<string> StatesAsync(double tileSize = 500)
                {
                    List<Building2DCentroid>? building2DCentroids = await building2DPostgreSQLConverter.GetBuilding2DCentroidsByCountyIdAsync(countyId);
                    Dictionary<string, Dictionary<double, BuildingSolarRadiationState>>? states = await building2DPostgreSQLConverter.BuildingSolarRadiationStatesAsync(buildingModelPostgreSQLConverter, buildingSolarRadiationPostgreSQLConverter, ePWFilePostgreSQLConverter, building2DCentroids, countyId, [0, 50], 400, GIS.Analytical.Solar.Constants.Default.SolarSolverVersion, tileSize);
                    Assert.NotNull(states);
                    return string.Join(" ", states!.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key[(gISScratch.Length + 1)..]}={string.Join(",", x.Value.OrderBy(y => y.Key).Select(y => y.Value))}"));
                }

                string ParametersJson(string members)
                {
                    return $"{{\"countyIds\":[{countyId}],\"radii\":[0,50],{members}}}";
                }

                // The buildings of the tiles with the radii each is to be solved for.
                async Task<string> TilesAsync(string members)
                {
                    NodeServerStepContext nodeServerStepContext = new(nodeUser.UserId, Guid.NewGuid(), ParametersJson(members), new Dictionary<string, List<string>>());
                    List<string> sha256s = (await nodeBuildingTilesServerStep.ExecuteAsync(nodeServerStepContext, CancellationToken.None)).Outputs!["tiles"];
                    IEnumerable<BuildingSolarRadiationTileBuilding> buildingSolarRadiationTileBuildings = sha256s.SelectMany(x => ReadArtifact<BuildingSolarRadiationTile>(x).Buildings!);
                    return string.Join(" ", buildingSolarRadiationTileBuildings.OrderBy(x => x.Reference, StringComparer.Ordinal).Select(x => $"{x.Reference![(gISScratch.Length + 1)..]}={string.Join(",", new double[] { 0, 50 }.Except(x.SolvedRadii ?? []))}"));
                }

                async Task<long?> CountAsync(string members)
                {
                    return (await nodeBuildingTilesServerStep.CountAsync(ParametersJson(members), CancellationToken.None))?.UnitCount;
                }

                // Asks until the comparison is made.
                async Task<NodeResultOverview> OverviewAsync(string token_Asking, string? parametersJson)
                {
                    string parameters = parametersJson is null ? string.Empty : $"&parameters={Uri.EscapeDataString(parametersJson)}";
                    for (int i = 0; ; i++)
                    {
                        using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/results/overview?workflow=overview&countyId={countyId}{parameters}", token_Asking);
                        if (httpResponseMessage.StatusCode != HttpStatusCode.Accepted)
                        {
                            return await ReadAsync<NodeResultOverview>(httpResponseMessage);
                        }

                        Assert.True(i < 600, "The comparison did not end in a minute.");
                        await Task.Delay(100);
                    }
                }

                // What the solve of the tray stores, with the input hashes.
                async Task SolveAsync()
                {
                    GISPostgreSQLConverterManager? gISPostgreSQLConverterManager = GIS.PostgreSQL.Create.GISPostgreSQLConverterManager(Core.xUnit.Query.UserFilesDirectory(typeof(Facts).Assembly), "GIS_PostgreSQL_Main_Test.conf", "GIS_PostgreSQL_Storage_Test.conf");
                    Assert.NotNull(gISPostgreSQLConverterManager);
                    PostgreSQLBuildingSolarRadiationSolveTask postgreSQLBuildingSolarRadiationSolveTask = new(gISPostgreSQLConverterManager!)
                    {
                        PostgreSQLBuildingSolarRadiationSolveOptions = new PostgreSQLBuildingSolarRadiationSolveOptions() { CountyIds = [countyId], Radii = [0, 50] }
                    };
                    TaskCompletionSource taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    postgreSQLBuildingSolarRadiationSolveTask.Stopped += (_, _) => taskCompletionSource.TrySetResult();
                    postgreSQLBuildingSolarRadiationSolveTask.Start();
                    await taskCompletionSource.Task.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.Null(postgreSQLBuildingSolarRadiationSolveTask.Exception);
                }
            }
            finally
            {
                await CleanGISScratchAsync(connectionData_Main, connectionData_Storage);
            }

            static (int, int, int, int, int, bool) Numbers(NodeResultOverview nodeResultOverview)
            {
                return (nodeResultOverview.CountyId, nodeResultOverview.UpToDateCount, nodeResultOverview.ChangedCount, nodeResultOverview.MissingCount, nodeResultOverview.UnknownAgeCount, nodeResultOverview.IsSharedDataWriter);
            }
        }
    }
}
