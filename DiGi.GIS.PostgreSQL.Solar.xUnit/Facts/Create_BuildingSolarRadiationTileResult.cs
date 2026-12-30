using DiGi.EPW.Classes;
using DiGi.GIS.Analytical.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DiGi.GIS.PostgreSQL.Solar.Compute;
using BuildingModel = DiGi.Analytical.Building.Classes.BuildingModel;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the solve entry, the batch engine and the job solve give byte-identical results for the same buildings at radii 0 and 50 m, and that a tile read back from its JSON string, as a solver node gets it, gives them too (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public async Task Create_BuildingSolarRadiationTileResult_Parity()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();
            List<BuildingModel> buildingModels = [SolarFixture_Box("R0", 0, 0, 10, 10, 10), SolarFixture_Box("R1", 20, 0, 10, 10, 15)];

            // The job solve, as before the entry existed.
            List<(BuildingModel BuildingModel, double XMin, double YMin, double XMax, double YMax)> neighbours = [.. buildingModels.Select(SolarFixture_Neighbour)];
            List<BuildingSolarRadiationSolveJob> buildingSolarRadiationSolveJobs = [];
            foreach (BuildingModel buildingModel in buildingModels)
            {
                Assert.True(buildingModel.TryGetValue(GIS.Analytical.Enums.BuildingModelParameter.Reference, out string? reference));
                foreach (double radius in new double[] { 0, 50 })
                {
                    buildingSolarRadiationSolveJobs.Add(new BuildingSolarRadiationSolveJob(buildingModel, reference!, buildingModel.SolarReceiverNormals()!, radius, 1, 7, ePWFile));
                }
            }

            List<string> expected = [.. buildingSolarRadiationSolveJobs.BuildingSolarRadiationSolveOutcomes(neighbours, 32_000).Select(x => Core.Convert.ToSystem_String(x.BuildingSolarRadiationResult)!)];

            MemoryBuildingSolarRadiationSolveTask memoryBuildingSolarRadiationSolveTask = new(ePWFile);
            memoryBuildingSolarRadiationSolveTask.BuildingModels.AddRange(buildingModels);
            memoryBuildingSolarRadiationSolveTask.Building2DCentroids.Add(SolarFixture_Centroid("R0", 5, 5));
            memoryBuildingSolarRadiationSolveTask.Building2DCentroids.Add(SolarFixture_Centroid("R1", 25, 5));
            memoryBuildingSolarRadiationSolveTask.PostgreSQLBuildingSolarRadiationSolveOptions = new() { Radii = [0, 50], CountyIds = [1] };
            Assert.True(await memoryBuildingSolarRadiationSolveTask.RunAsync(CancellationToken.None));

            Assert.Equal(expected, Assert.Single(memoryBuildingSolarRadiationSolveTask.Writes).BuildingSolarRadiationResults.Select(x => Core.Convert.ToSystem_String(x)!));

            BuildingSolarRadiationTile buildingSolarRadiationTile = SolarFixture_Tile(buildingModels, buildingModels);
            BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions = new() { Radii = [0, 50] };

            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, buildingSolarRadiationSolveOptions);
            Assert.NotNull(buildingSolarRadiationTileResult);
            Assert.Equal(4, buildingSolarRadiationTileResult.SolvedCount);
            Assert.Equal(expected, SolarFixture_Strings(buildingSolarRadiationTileResult));

            BuildingSolarRadiationTile? buildingSolarRadiationTile_Json = Core.Convert.ToDiGi<BuildingSolarRadiationTile>(Core.Convert.ToSystem_String(buildingSolarRadiationTile))?.FirstOrDefault();
            Assert.Equal(expected, SolarFixture_Strings(buildingSolarRadiationTile_Json.BuildingSolarRadiationTileResult(ePWFile, buildingSolarRadiationSolveOptions)));
        }

        /// <summary>
        /// Verifies how the context is used: radius 0 ignores it, radius 50 m is shaded by it, a model outside the circle changes nothing, and a receiver present in the context does not shade itself (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public void Create_BuildingSolarRadiationTileResult_Context()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();
            BuildingModel buildingModel = SolarFixture_Box("R0", 0, 0, 10, 10, 10);
            BuildingModel buildingModel_Near = SolarFixture_Box("N", 12, 0, 10, 10, 30);
            BuildingModel buildingModel_Far = SolarFixture_Box("F", 500, 0, 10, 10, 30);

            List<string> Solve(double radius, params BuildingModel[] buildingModels_Context)
            {
                return SolarFixture_Strings(SolarFixture_Tile([buildingModel], buildingModels_Context).BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [radius] }));
            }

            List<string> isolated = Solve(0);
            Assert.Single(isolated);
            Assert.Equal(isolated, Solve(0, buildingModel_Near));

            List<string> alone = Solve(50);
            List<string> shaded = Solve(50, buildingModel_Near);
            Assert.NotEqual(alone, shaded);
            Assert.Equal(alone, Solve(50, buildingModel, buildingModel_Far));
            Assert.Equal(shaded, Solve(50, buildingModel, buildingModel_Near, buildingModel_Far));
        }

        /// <summary>
        /// Verifies the counts and failure samples of the entry against the batch engine over the same buildings: solved, already stored, without a model, without an envelope, without weather, over the caster ceiling and over the receiver ceiling (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public async Task Create_BuildingSolarRadiationTileResult_Counts()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();
            BuildingModel buildingModel_1 = SolarFixture_Box("R0", 0, 0, 10, 10, 10);
            BuildingModel buildingModel_2 = SolarFixture_Box("R1", 20, 0, 10, 10, 15);
            BuildingModel buildingModel_Open = SolarFixture_Open("Open", 60);
            List<BuildingModel> buildingModels = [buildingModel_1, buildingModel_2, buildingModel_Open];

            // A caster ceiling of 13 lets the building alone (2 triangles) through and stops it among its neighbours; a
            // receiver ceiling of 4 stops every box, which has five receiving surfaces.
            foreach ((int receiverCountMax, int casterTriangleCountMax) in new[] { (400, 13), (4, 32_000) })
            {
                MemoryBuildingSolarRadiationSolveTask memoryBuildingSolarRadiationSolveTask = new(ePWFile);
                memoryBuildingSolarRadiationSolveTask.BuildingModels.AddRange(buildingModels);
                memoryBuildingSolarRadiationSolveTask.Building2DCentroids.Add(SolarFixture_Centroid("R0", 5, 5));
                memoryBuildingSolarRadiationSolveTask.Building2DCentroids.Add(SolarFixture_Centroid("R1", 25, 5));
                memoryBuildingSolarRadiationSolveTask.Building2DCentroids.Add(SolarFixture_Centroid("M", 45, 5));
                memoryBuildingSolarRadiationSolveTask.Building2DCentroids.Add(SolarFixture_Centroid("Open", 65, 5));
                memoryBuildingSolarRadiationSolveTask.SolvedReferences[0] = ["R1"];
                memoryBuildingSolarRadiationSolveTask.PostgreSQLBuildingSolarRadiationSolveOptions = new() { Radii = [0, 50], CountyIds = [1], ReceiverCountMax = receiverCountMax, CasterTriangleCountMax = casterTriangleCountMax };
                Assert.True(await memoryBuildingSolarRadiationSolveTask.RunAsync(CancellationToken.None));

                BuildingSolarRadiationTile buildingSolarRadiationTile = new(1,
                [
                    new BuildingSolarRadiationTileBuilding("R0", buildingModel_1, 7, null),
                    new BuildingSolarRadiationTileBuilding("R1", buildingModel_2, 7, [0]),
                    new BuildingSolarRadiationTileBuilding("Open", buildingModel_Open, 7, null),
                    new BuildingSolarRadiationTileBuilding("M", null, null, null),
                ], buildingModels);

                BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0, 50], ReceiverCountMax = receiverCountMax, CasterTriangleCountMax = casterTriangleCountMax });
                Assert.NotNull(buildingSolarRadiationTileResult);

                Assert.Equal(memoryBuildingSolarRadiationSolveTask.SolvedCount, buildingSolarRadiationTileResult.SolvedCount);
                Assert.Equal(memoryBuildingSolarRadiationSolveTask.SkippedExistingCount, buildingSolarRadiationTileResult.SkippedExistingCount);
                Assert.Equal(memoryBuildingSolarRadiationSolveTask.NotSolvableCount, buildingSolarRadiationTileResult.NotSolvableCount);
                Assert.Equal(memoryBuildingSolarRadiationSolveTask.OverCeilingCount, buildingSolarRadiationTileResult.OverCeilingCount);
                Assert.Equal(memoryBuildingSolarRadiationSolveTask.FailedCount, buildingSolarRadiationTileResult.FailedCount);
                Assert.Equal(memoryBuildingSolarRadiationSolveTask.ProcessedBuildingCount, buildingSolarRadiationTileResult.ProcessedBuildingCount);
                Assert.Equal(memoryBuildingSolarRadiationSolveTask.FailureSamples, buildingSolarRadiationTileResult.FailureSamples);

                Assert.Equal(receiverCountMax == 4 ? 0 : 1, buildingSolarRadiationTileResult.SolvedCount);
                Assert.Equal(1, buildingSolarRadiationTileResult.SkippedExistingCount);
                Assert.Equal(4, buildingSolarRadiationTileResult.NotSolvableCount);
                Assert.Equal(receiverCountMax == 4 ? 3 : 2, buildingSolarRadiationTileResult.OverCeilingCount);
                Assert.Equal(4, buildingSolarRadiationTileResult.ProcessedBuildingCount);
                Assert.Equal(["Open: not solvable, it has no closed external envelope"], buildingSolarRadiationTileResult.FailureSamples);
            }
        }

        /// <summary>
        /// Verifies that a result that cannot be stored is counted as failed with a sample, and that the outcome of every job reaches the caller in job order (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public void Create_BuildingSolarRadiationTileResult_Failed()
        {
            BuildingModel buildingModel = SolarFixture_Box("R0", 0, 0, 10, 10, 10);
            Assert.True(buildingModel.SetValue(GIS.Analytical.Enums.BuildingModelParameter.Reference, string.Empty, new Core.Parameter.Classes.SetValueSettings(true, false)));

            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes = [];
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(1, [new BuildingSolarRadiationTileBuilding("R0", buildingModel, 7, null)], null);
            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(new Dictionary<int, EPWFile?>() { [7] = SolarFixture_EPWFile() }, new BuildingSolarRadiationSolveOptions() { Radii = [0, 50] }, buildingSolarRadiationSolveOutcomes.Add);

            Assert.NotNull(buildingSolarRadiationTileResult);
            Assert.Equal(2, buildingSolarRadiationTileResult.FailedCount);
            // Failures for lack of a result are not out-of-memory failures; only those are counted (DiGi-Organization/DiGi.Node#59).
            Assert.Equal(0, buildingSolarRadiationTileResult.OutOfMemoryCount);
            Assert.Equal(0, buildingSolarRadiationTileResult.SolvedCount);
            Assert.Equal(["R0 at 0 m: the solve produced no result that can be stored", "R0 at 50 m: the solve produced no result that can be stored"], buildingSolarRadiationTileResult.FailureSamples);
            Assert.Equal(new double[] { 0, 50 }, buildingSolarRadiationSolveOutcomes.Select(x => x.BuildingSolarRadiationSolveJob.Radius));
        }

        /// <summary>
        /// Verifies the weather of the entry: each building is solved and stored with its own station, one whose station has no file or that has no station is not solvable, and the single file overload gives every station id the same file (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public void Create_BuildingSolarRadiationTileResult_Weather()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(1,
            [
                new BuildingSolarRadiationTileBuilding("R0", SolarFixture_Box("R0", 0, 0, 10, 10, 10), 7, null),
                new BuildingSolarRadiationTileBuilding("R1", SolarFixture_Box("R1", 20, 0, 10, 10, 10), 8, null),
                new BuildingSolarRadiationTileBuilding("R2", SolarFixture_Box("R2", 40, 0, 10, 10, 10), 9, null),
                new BuildingSolarRadiationTileBuilding("R3", SolarFixture_Box("R3", 60, 0, 10, 10, 10), null, null),
            ], null);
            BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions = new() { Radii = [0] };

            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(new Dictionary<int, EPWFile?>() { [7] = ePWFile, [8] = ePWFile }, buildingSolarRadiationSolveOptions);
            Assert.NotNull(buildingSolarRadiationTileResult);
            Assert.Equal(["7", "8"], buildingSolarRadiationTileResult.BuildingSolarRadiationResults!.Select(x => x.WeatherSourceId));
            Assert.Equal(2, buildingSolarRadiationTileResult.NotSolvableCount);
            Assert.Equal(["R2: not solvable, no weather file could be read for it", "R3: not solvable, no weather file could be read for it"], buildingSolarRadiationTileResult.FailureSamples);

            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult_Single = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, buildingSolarRadiationSolveOptions);
            Assert.NotNull(buildingSolarRadiationTileResult_Single);
            Assert.Equal(["7", "8", "9"], buildingSolarRadiationTileResult_Single.BuildingSolarRadiationResults!.Select(x => x.WeatherSourceId));
            Assert.Equal(1, buildingSolarRadiationTileResult_Single.NotSolvableCount);
        }

        /// <summary>
        /// Verifies that the progress rises batch by batch to the number of buildings, counting a building with every radius stored at once, and that a cancelled token, before or during the solve, throws <see cref="OperationCanceledException"/> (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public void Create_BuildingSolarRadiationTileResult_Progress()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(1,
            [
                new BuildingSolarRadiationTileBuilding("R0", SolarFixture_Box("R0", 0, 0, 10, 10, 10), 7, [0]),
                new BuildingSolarRadiationTileBuilding("R1", SolarFixture_Box("R1", 20, 0, 10, 10, 10), 7, null),
                new BuildingSolarRadiationTileBuilding("R2", SolarFixture_Box("R2", 40, 0, 10, 10, 10), 7, null),
            ], null);
            BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions = new() { Radii = [0], BuildingBatchSize = 1 };

            List<long> counts = [];
            Assert.NotNull(buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, buildingSolarRadiationSolveOptions, new SolarFixture_Progress(counts.Add)));
            Assert.Equal([1, 2, 3], counts);

            using CancellationTokenSource cancellationTokenSource = new();
            counts.Clear();
            SolarFixture_Progress solarFixture_Progress = new(x =>
            {
                counts.Add(x);
                if (x == 2)
                {
                    cancellationTokenSource.Cancel();
                }
            });

            Assert.ThrowsAny<OperationCanceledException>(() => buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, buildingSolarRadiationSolveOptions, solarFixture_Progress, cancellationTokenSource.Token));
            Assert.Equal([1, 2], counts);

            Assert.ThrowsAny<OperationCanceledException>(() => buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, buildingSolarRadiationSolveOptions, cancellationToken: cancellationTokenSource.Token));
        }

        /// <summary>
        /// Verifies the batch size at its bounds: batches of 10 and of 1000 over twelve buildings give the results of the default batch (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public void Create_BuildingSolarRadiationTileResult_BatchSize()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();
            List<BuildingModel> buildingModels = [];
            for (int i = 0; i < 12; i++)
            {
                buildingModels.Add(SolarFixture_Box("R" + i, i * 20, 0, 10, 10, 10));
            }

            BuildingSolarRadiationTile buildingSolarRadiationTile = SolarFixture_Tile(buildingModels, buildingModels);

            List<string> expected = SolarFixture_Strings(buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0] }));
            Assert.Equal(12, expected.Count);
            Assert.Equal(expected, SolarFixture_Strings(buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0], BuildingBatchSize = 10 })));
            Assert.Equal(expected, SolarFixture_Strings(buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0], BuildingBatchSize = 1000 })));
        }

        /// <summary>
        /// Verifies the other options at their bounds: automatic and single degree of parallelism give the same results; radii of 0 and 500 m are solved; a building cap of 1 solves the first building only and leaves a one-building tile as it is; and unusable input gives null (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public void Create_BuildingSolarRadiationTileResult_Bounds()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();
            List<BuildingModel> buildingModels = [SolarFixture_Box("R0", 0, 0, 10, 10, 10), SolarFixture_Box("R1", 20, 0, 10, 10, 15)];
            BuildingSolarRadiationTile buildingSolarRadiationTile = SolarFixture_Tile(buildingModels, buildingModels);
            BuildingSolarRadiationTile buildingSolarRadiationTile_One = SolarFixture_Tile([buildingModels[0]], buildingModels);

            BuildingSolarRadiationTileResult Solve(BuildingSolarRadiationTile buildingSolarRadiationTile_Temp, BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions)
            {
                BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = buildingSolarRadiationTile_Temp.BuildingSolarRadiationTileResult(ePWFile, buildingSolarRadiationSolveOptions);
                Assert.NotNull(buildingSolarRadiationTileResult);
                return buildingSolarRadiationTileResult;
            }

            List<string> expected = SolarFixture_Strings(Solve(buildingSolarRadiationTile, new() { Radii = [0] }));
            Assert.Equal(2, expected.Count);
            Assert.Equal(expected, SolarFixture_Strings(Solve(buildingSolarRadiationTile, new() { Radii = [0], MaxDegreeOfParallelism = 1 })));

            BuildingSolarRadiationTileResult buildingSolarRadiationTileResult_Capped = Solve(buildingSolarRadiationTile, new() { Radii = [0], BuildingCountMax = 1 });
            Assert.Equal(expected.Take(1), SolarFixture_Strings(buildingSolarRadiationTileResult_Capped));
            Assert.Equal(1, buildingSolarRadiationTileResult_Capped.ProcessedBuildingCount);
            Assert.Equal(expected.Take(1), SolarFixture_Strings(Solve(buildingSolarRadiationTile_One, new() { Radii = [0] })));
            Assert.Equal(expected.Take(1), SolarFixture_Strings(Solve(buildingSolarRadiationTile_One, new() { Radii = [0], BuildingCountMax = 1 })));

            BuildingSolarRadiationTileResult buildingSolarRadiationTileResult_Radii = Solve(buildingSolarRadiationTile_One, new() { Radii = [500, 0, 0.04] });
            Assert.Equal(new double[] { 0, 500 }, buildingSolarRadiationTileResult_Radii.BuildingSolarRadiationResults!.Select(x => x.Radius));

            Assert.Null(((BuildingSolarRadiationTile?)null).BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions()));
            Assert.Null(buildingSolarRadiationTile.BuildingSolarRadiationTileResult((EPWFile?)null, new BuildingSolarRadiationSolveOptions()));
            Assert.Null(buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, null));
            Assert.Null(buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [-1, double.NaN] }));
        }

        /// <summary>
        /// Verifies that the compute stays usable by a solver node: the project of the entry has no framework reference, WPF or ComputeSharp, and its assembly references none (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [Fact]
        public void Create_BuildingSolarRadiationTileResult_References()
        {
            string? directory = Core.xUnit.Query.FilesDirectory(Assembly.GetExecutingAssembly());
            Assert.NotNull(directory);

            string path = Path.GetFullPath(Path.Combine(directory, "..", "..", "DiGi.GIS.PostgreSQL", "DiGi.GIS.PostgreSQL.Solar", "DiGi.GIS.PostgreSQL.Solar.csproj"));
            string project = File.ReadAllText(path);
            foreach (string value in new string[] { "FrameworkReference", "UseWPF", "ComputeSharp" })
            {
                Assert.DoesNotContain(value, project);
            }

            Assert.DoesNotContain(typeof(BuildingSolarRadiationTile).Assembly.GetReferencedAssemblies(), x => x.Name is string name && (name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) || name.StartsWith("Presentation", StringComparison.Ordinal) || name.StartsWith("ComputeSharp", StringComparison.Ordinal) || name == "WindowsBase"));
        }

        private static List<string> SolarFixture_Strings(BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult)
        {
            Assert.NotNull(buildingSolarRadiationTileResult);

            return [.. (buildingSolarRadiationTileResult.BuildingSolarRadiationResults ?? []).Select(x => Core.Convert.ToSystem_String(x)!)];
        }

        /// <summary>
        /// Builds a tile of county part 1 whose receivers are all solved with station 7.
        /// </summary>
        private static BuildingSolarRadiationTile SolarFixture_Tile(IEnumerable<BuildingModel> buildingModels, IEnumerable<BuildingModel> buildingModels_Context)
        {
            List<BuildingSolarRadiationTileBuilding> buildings = [];
            foreach (BuildingModel buildingModel in buildingModels)
            {
                Assert.True(buildingModel.TryGetValue(GIS.Analytical.Enums.BuildingModelParameter.Reference, out string? reference));
                buildings.Add(new BuildingSolarRadiationTileBuilding(reference, buildingModel, 7, null));
            }

            return new BuildingSolarRadiationTile(1, buildings, buildingModels_Context);
        }

        /// <summary>
        /// A progress that reports on the calling thread, so the values and their order are those of the solve.
        /// </summary>
        private sealed class SolarFixture_Progress : IProgress<long>
        {
            private readonly Action<long> action;

            public SolarFixture_Progress(Action<long> action)
            {
                this.action = action;
            }

            public void Report(long value)
            {
                action(value);
            }
        }
    }
}
