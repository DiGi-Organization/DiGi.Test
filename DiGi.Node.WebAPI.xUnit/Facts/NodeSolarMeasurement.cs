using DiGi.Analytical.Building.Classes;
using DiGi.GIS.Classes;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.SolarMeasurement;
using DiGi.Node.SolarMeasurement.Classes;
using DiGi.Node.WebAPI.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        private static readonly NodeSolarTolerances nodeSolarTolerances_Measurement = Query.NodeSolarTolerances(1)!;

        private static SurfaceSolarRadiation MeasurementSurface(string reference, Action<byte[]>? action = null, double skyVisibility = 0.5, double irradiation = 100, double ground = 0.01, double energy = 1000, int hourCount = 8760)
        {
            // Daylight from 6:00 to 18:00, as the solver stores it: at night every factor is 0.
            byte[] shadingFactors = new byte[hourCount];
            for (int i = 0; i < hourCount; i++)
            {
                shadingFactors[i] = (byte)(i % 24 is >= 6 and < 18 ? 128 : 0);
            }

            action?.Invoke(shadingFactors);
            return new SurfaceSolarRadiation(reference, 10, new Geometry.Spatial.Classes.Vector3D(0, 0, 1), skyVisibility, 0.5, irradiation, 90, 10, ground, 100, energy, shadingFactors);
        }

        private static SurfaceSolarRadiation[] MeasurementSurfaces(SurfaceSolarRadiation? surfaceSolarRadiation = null)
        {
            return [surfaceSolarRadiation ?? MeasurementSurface("S0"), .. Enumerable.Range(1, 9).Select(x => MeasurementSurface("S" + x))];
        }

        private static BuildingSolarRadiationResult MeasurementResult(string reference, IEnumerable<SurfaceSolarRadiation> surfaceSolarRadiations, double radius = 0)
        {
            return new BuildingSolarRadiationResult(reference, 1, 1, radius, 1, GIS.Enums.WeatherSourceType.EPW, "1", null, null, null, null, surfaceSolarRadiations);
        }

        private static SolarTileSolve MeasurementTile(BuildingSolarRadiationResult[] buildingSolarRadiationResults, params SolarTileOutcome[] solarTileOutcomes)
        {
            return new SolarTileSolve(
                "run",
                [.. buildingSolarRadiationResults.Select(x => new SolarTileOutcome() { Reference = x.Reference!, Radius = x.Radius, Type = "Solved" }), .. solarTileOutcomes],
                new BuildingSolarRadiationTileResult(1, buildingSolarRadiationResults, 0, 0, 0, 0, 0, null));
        }

        private static SolarLabelComparison MeasurementComparison(SolarTileSolve solarTileSolve_Reference, SolarTileSolve? solarTileSolve, NodeSolarTolerances? nodeSolarTolerances_Trial = null)
        {
            SolarLabelComparison result = new(MeasurementMachine());
            result.AddSolarTile(solarTileSolve_Reference, solarTileSolve, nodeSolarTolerances_Measurement, nodeSolarTolerances_Trial);
            return result;
        }

        private static SolarMachine MeasurementMachine(string label = "a", int solverVersion = 1, string? setHash = "set", string assemblyHash = "hash", string dotNet = "D")
        {
            return new SolarMachine() { Label = label, Processor = "P", ProcessorCount = 1, Features = [], IsFMA3Off = false, Windows = "W", MathLibrary = "M", DotNet = dotNet, MathFingerprint = "F", SolverVersion = solverVersion, SetHash = setHash, Assemblies = new(StringComparer.Ordinal) { ["DiGi.Solar"] = assemblyHash, ["DiGi.GIS"] = "hash", ["DiGi.Geometry"] = "hash" }, Assemblies_Missing = [] };
        }

        private static bool IsMeasurementDisagreement(SolarLabelComparison solarLabelComparison)
        {
            return solarLabelComparison.IsDisagreement(solarLabelComparison.Comparisons, nodeSolarTolerances_Measurement);
        }

        /// <summary>
        /// Verifies that the measurement finds nothing between a result and itself: every value equal, no gap, no jump, no refusal in any draw, and a near zero of 0 that small values stand behind (DiGi.Node#15).
        /// </summary>
        [Fact]
        public void NodeSolarMeasurement_Same()
        {
            SolarTileSolve solarTileSolve = MeasurementTile([.. Enumerable.Range(0, 6).Select(x => MeasurementResult("R" + x, MeasurementSurfaces()))]);
            SolarLabelComparison solarLabelComparison = MeasurementComparison(solarTileSolve, solarTileSolve);

            Assert.Equal(6, solarLabelComparison.Count_Compared);
            Assert.Empty(solarLabelComparison.Gaps);
            Assert.Empty(solarLabelComparison.Jumps);
            Assert.Empty(solarLabelComparison.Outliers);
            Assert.Equal(6 * 10 * 8760, solarLabelComparison.StepCounts[0]);
            Assert.Equal(6 * 10 * 4380, solarLabelComparison.StepCounts_Daylight[0]);
            Assert.All(solarLabelComparison.Quantities.Values, x => Assert.All(x.Absolute, y => Assert.Equal(0, y)));
            Assert.Equal(60, solarLabelComparison.Quantities["Ground"].Count_Small);
            Assert.Equal(0, solarLabelComparison.Quantities["Ground"].NearZero);
            Assert.Equal(0, solarLabelComparison.Quantities["Energy"].Count_Small);
            Assert.Equal(0, SolarMeasurement.Query.HonestRefusalShare(solarLabelComparison.Comparisons.Values, nodeSolarTolerances_Measurement, 5));
            Assert.Null(SolarMeasurement.Query.HonestRefusalShare(solarLabelComparison.Comparisons.Values, nodeSolarTolerances_Measurement, 7));
        }

        /// <summary>
        /// Verifies that whatever only one machine has is a gap and a disagreement: a missing tile, building, radius, surface or hour, another or a repeated surface, a value that is not possible, and a failure on one side or for another reason. Only a result the reference cannot confirm is one the server would dispute. What fails on both sides for the same reason is listed, and is no difference.
        /// </summary>
        [Fact]
        public void NodeSolarMeasurement_Gaps()
        {
            SolarTileOutcome Failure(string reason) => new() { Reference = "R1", Radius = 0, Type = "Failed", Reason = reason };
            SolarTileSolve solarTileSolve_Reference = MeasurementTile([MeasurementResult("R0", MeasurementSurfaces()), MeasurementResult("R0", MeasurementSurfaces(), 50)], Failure("A"));
            void IsGap(SolarTileSolve? solarTileSolve, int count = 1, bool isDispute = false)
            {
                SolarLabelComparison solarLabelComparison = MeasurementComparison(solarTileSolve_Reference, solarTileSolve);
                Assert.Equal(count, solarLabelComparison.Gaps.Count);
                Assert.True(IsMeasurementDisagreement(solarLabelComparison));

                // The server never disputes what a machine did not send, so only its opposite counts for the share of refused samples.
                Assert.Equal(isDispute, solarLabelComparison.Comparisons.Values.Any(x => x.Count_Refused > 0));
            }

            SolarLabelComparison solarLabelComparison_Same = MeasurementComparison(solarTileSolve_Reference, solarTileSolve_Reference);
            Assert.Empty(solarLabelComparison_Same.Gaps);
            Assert.Single(solarLabelComparison_Same.Failures_Both);
            Assert.False(IsMeasurementDisagreement(solarLabelComparison_Same));

            BuildingSolarRadiationResult buildingSolarRadiationResult_50 = MeasurementResult("R0", MeasurementSurfaces(), 50);
            IsGap(null, 3);
            IsGap(MeasurementTile([], Failure("A")), 2);
            IsGap(MeasurementTile([buildingSolarRadiationResult_50], Failure("A")));
            IsGap(MeasurementTile([MeasurementResult("R0", MeasurementSurfaces()), buildingSolarRadiationResult_50]));
            IsGap(MeasurementTile([MeasurementResult("R0", MeasurementSurfaces()), buildingSolarRadiationResult_50], Failure("B")));
            IsGap(MeasurementTile([MeasurementResult("R0", MeasurementSurfaces()), buildingSolarRadiationResult_50, MeasurementResult("R1", MeasurementSurfaces())]), isDispute: true);

            foreach (SurfaceSolarRadiation[] surfaceSolarRadiations in new SurfaceSolarRadiation[][]
            {
                [],
                [.. MeasurementSurfaces().Skip(1)],
                MeasurementSurfaces(MeasurementSurface("S0", hourCount: 8759)),
                MeasurementSurfaces(MeasurementSurface("S9")),
                MeasurementSurfaces(MeasurementSurface("S10")),
                MeasurementSurfaces(MeasurementSurface("S0", skyVisibility: double.NaN)),
            })
            {
                IsGap(MeasurementTile([MeasurementResult("R0", surfaceSolarRadiations), buildingSolarRadiationResult_50], Failure("A")));
            }

            // The mirror: something the reference does not have.
            Assert.Single(MeasurementComparison(MeasurementTile([buildingSolarRadiationResult_50], Failure("A")), solarTileSolve_Reference).Gaps);
        }

        /// <summary>
        /// Verifies that a planted difference lands in its own quantity, and that a jump in ten hours of one surface is one jump of ten hours: it keeps out of the near zero value, and night hours change only the count over all hours.
        /// </summary>
        [Fact]
        public void NodeSolarMeasurement_Planted()
        {
            SolarTileSolve solarTileSolve_Reference = MeasurementTile([MeasurementResult("R0", MeasurementSurfaces())]);
            SolarLabelComparison Compare(SurfaceSolarRadiation surfaceSolarRadiation) => MeasurementComparison(solarTileSolve_Reference, MeasurementTile([MeasurementResult("R0", MeasurementSurfaces(surfaceSolarRadiation))]));

            SolarLabelComparison solarLabelComparison = Compare(MeasurementSurface("S0", irradiation: 101));
            Assert.Equal(1, solarLabelComparison.Quantities["Irradiation"].Absolute.Max(), 12);
            Assert.Equal(1.0 / 101, solarLabelComparison.Quantities["Irradiation"].Relative.Max(), 12);
            Assert.Equal(1, solarLabelComparison.Quantities["Irradiation"].Absolute.Count(x => x != 0));
            Assert.All(solarLabelComparison.Quantities.Where(x => x.Key != "Irradiation"), x => Assert.Equal(0, x.Value.Absolute.Max()));
            Assert.Equal("Irradiation", Assert.Single(solarLabelComparison.Outliers).Quantity);

            BuildingSolarRadiationResult buildingSolarRadiationResult_Normal = MeasurementResult("R0", MeasurementSurfaces(new SurfaceSolarRadiation("S0", 10, new Geometry.Spatial.Classes.Vector3D(0, 0.5, 1), 0.5, 0.5, 100, 90, 10, 0.01, 100, 1000, MeasurementSurface("S0").ShadingFactors)));
            Assert.Equal(0.5, MeasurementComparison(solarTileSolve_Reference, MeasurementTile([buildingSolarRadiationResult_Normal])).NormalDifference_Max, 12);

            // Ten days at 9:00, one of them larger than the others; the small value of the surface moves with it.
            solarLabelComparison = Compare(MeasurementSurface("S0", x =>
            {
                for (int i = 0; i < 10; i++)
                {
                    x[(i * 24) + 9] = (byte)(i == 4 ? 88 : 126);
                }
            }, ground: 0.02, energy: 1001));
            SolarJump solarJump = Assert.Single(solarLabelComparison.Jumps);
            Assert.Equal(Enumerable.Range(0, 10).Select(x => (x * 24) + 9), solarJump.Hours);
            Assert.Equal(40, solarJump.StepCount_Max);
            Assert.Equal(1.0 / 1001, solarJump.EnergyDifference, 12);
            Assert.Equal((9, 1), (solarLabelComparison.StepCounts[2], solarLabelComparison.StepCounts[40]));
            Assert.Equal(0, solarLabelComparison.Quantities["Ground"].NearZero);
            Assert.Equal(9, solarLabelComparison.Quantities["Ground"].Count_Small);
            Assert.Equal(10, solarLabelComparison.Outliers.Count(x => x.Quantity == "ShadingFactor"));

            // The same small value without a jump is what near zero is about, and one step alone is no jump.
            solarLabelComparison = Compare(MeasurementSurface("S0", x => x[9] = 129, ground: 0.02));
            Assert.Empty(solarLabelComparison.Jumps);
            Assert.Equal(1, solarLabelComparison.StepCounts[1]);
            Assert.Equal(0.01, solarLabelComparison.Quantities["Ground"].NearZero, 12);

            // Night hours are equal and only make the count over all hours larger; an hour shaded on one machine only is no night hour.
            Assert.Equal(87600, solarLabelComparison.StepCounts.Sum());
            Assert.Equal(43800, solarLabelComparison.StepCounts_Daylight.Sum());
            solarLabelComparison = Compare(MeasurementSurface("S0", x => x[2] = 200));
            Assert.Equal(1, solarLabelComparison.StepCounts_Daylight[200]);
            Assert.Equal(43810, solarLabelComparison.StepCounts_Daylight.Sum());
        }

        /// <summary>
        /// Verifies that the verdict of the measurement is the one of the server's check, just inside and just outside each limit, and that trial limits are judged beside those of today.
        /// </summary>
        [Fact]
        public void NodeSolarMeasurement_Verdict()
        {
            SurfaceSolarRadiation[] surfaceSolarRadiations_Reference = MeasurementSurfaces();
            SolarTileSolve solarTileSolve_Reference = MeasurementTile([MeasurementResult("R0", surfaceSolarRadiations_Reference)]);
            void IsVerdict(bool isDisagreement, SurfaceSolarRadiation surfaceSolarRadiation)
            {
                BuildingSolarRadiationResult buildingSolarRadiationResult = MeasurementResult("R0", MeasurementSurfaces(surfaceSolarRadiation));
                NodeSolarComparison nodeSolarComparison = new();
                nodeSolarComparison.CompareNodeSolarResults(buildingSolarRadiationResult, MeasurementResult("R0", surfaceSolarRadiations_Reference), nodeSolarTolerances_Measurement);
                Assert.Equal(isDisagreement, nodeSolarComparison.IsNodeSolarDisagreement(nodeSolarTolerances_Measurement));
                Assert.Equal(isDisagreement, IsMeasurementDisagreement(MeasurementComparison(solarTileSolve_Reference, MeasurementTile([buildingSolarRadiationResult]))));
            }

            // One of 20 visibilities or 70 values is more than 1 %, so the percentile limit decides alone.
            IsVerdict(false, MeasurementSurface("S0", skyVisibility: 0.5 + 9e-10));
            IsVerdict(true, MeasurementSurface("S0", skyVisibility: 0.5 + 1.1e-9));
            IsVerdict(false, MeasurementSurface("S0", irradiation: 100 * (1 + 9e-7)));
            IsVerdict(true, MeasurementSurface("S0", irradiation: 100 * (1 + 1.1e-6)));
            IsVerdict(false, MeasurementSurface("S0", ground: 0.01 + 9e-7));
            IsVerdict(true, MeasurementSurface("S0", ground: 0.01 + 1.1e-6));
            IsVerdict(false, MeasurementSurface("S0", x => x[9] = 129));
            IsVerdict(true, MeasurementSurface("S0", x => x[9] = 130));

            // One step in 1 % of the 87,600 hours is allowed, and in one more is not.
            static Action<byte[]> Steps(int count) => x =>
            {
                for (int i = 0; i < count; i++)
                {
                    x[i]++;
                }
            };
            IsVerdict(false, MeasurementSurface("S0", Steps(875)));
            IsVerdict(true, MeasurementSurface("S0", Steps(877)));

            NodeSolarTolerances nodeSolarTolerances_Trial = new(0.99, 2, 1e-9, 1e-6, 1e-6, 1e-3, 1e-3, 1e-6);
            SolarLabelComparison solarLabelComparison = MeasurementComparison(solarTileSolve_Reference, MeasurementTile([MeasurementResult("R0", MeasurementSurfaces(MeasurementSurface("S0", x => x[9] = 130)))]), nodeSolarTolerances_Trial);
            Assert.True(IsMeasurementDisagreement(solarLabelComparison));
            Assert.False(solarLabelComparison.IsDisagreement(solarLabelComparison.Comparisons_Trial, nodeSolarTolerances_Trial));
        }

        /// <summary>
        /// Verifies the drawn share of refused samples: one refused building of ten is in half of the samples of five, and small errors in many buildings are refused although no single building passes a hard limit.
        /// </summary>
        [Fact]
        public void NodeSolarMeasurement_HonestRefusalShare()
        {
            static double Share(params NodeSolarComparison[] nodeSolarComparisons) => SolarMeasurement.Query.HonestRefusalShare(nodeSolarComparisons, nodeSolarTolerances_Measurement, 5)!.Value;
            static NodeSolarComparison[] Comparisons(int count, long exceeded, long refused = 0) => [.. Enumerable.Range(0, count).Select(x => new NodeSolarComparison() { Counts = { [Enums.NodeSolarQuantity.ShadingFactor] = 1000 }, Counts_Exceeded = { [Enums.NodeSolarQuantity.ShadingFactor] = exceeded }, Count_Refused = refused })];

            Assert.InRange(Share([.. Comparisons(9, 0), .. Comparisons(1, 0, 1)]), 0.47, 0.53);
            Assert.Equal(0, Share(Comparisons(10, 10)));
            Assert.Equal(1, Share(Comparisons(10, 11)));

            // The measured share alone looks too good: the bound grows with each refused building. 0 of n is 1 - 0.05^(1/n); 1 of 10 is the value of the tables of Clopper and Pearson.
            Assert.Equal(1 - Math.Pow(0.05, 0.001), SolarMeasurement.Query.RefusedShareMax(1000, 0), 9);
            Assert.Equal(0.3942, SolarMeasurement.Query.RefusedShareMax(10, 1), 4);
            Assert.InRange(SolarMeasurement.Query.RefusedShareMax(1000, 1), 0.0047, 0.0048);
            Assert.InRange(SolarMeasurement.Query.RefusedShareMax(100000, 50000), 0.5025, 0.5027);
            Assert.Equal((1, 1), (SolarMeasurement.Query.RefusedShareMax(5, 5), SolarMeasurement.Query.RefusedShareMax(0, 0)));

            // One building with 40 of 1,000 values off is within the 1 % of a sample of 5,000 values; two are not. Both are in a sample of 5 of 10 in 2 of 9 cases.
            Assert.InRange(Share([.. Comparisons(8, 0), .. Comparisons(2, 40)]), 0.19, 0.25);
        }

        /// <summary>
        /// Verifies which runs are not compared: another set (buildings, weather or options), another solver version or .NET, an assembly of another build or on one machine only, and a run that names no assemblies.
        /// </summary>
        [Fact]
        public void NodeSolarMeasurement_Machines()
        {
            SolarMachine solarMachine = MeasurementMachine();
            Assert.Null(solarMachine.SolarMachineDifference(MeasurementMachine("b")));

            // The tiles hold this hash, so it must survive machine.json. "DiGi.GIS" comes before "DiGi.Geometry" by character codes and after it by language rules.
            Assert.Equal(solarMachine.SolarMachineHash(), JsonSerializer.Deserialize<SolarMachine>(JsonSerializer.Serialize(solarMachine))!.SolarMachineHash());
            Assert.Contains("another set", solarMachine.SolarMachineDifference(MeasurementMachine(setHash: "other")), StringComparison.Ordinal);
            Assert.NotNull(MeasurementMachine(setHash: null).SolarMachineDifference(MeasurementMachine(setHash: null)));
            Assert.Contains("solver version 2", solarMachine.SolarMachineDifference(MeasurementMachine(solverVersion: 2)), StringComparison.Ordinal);
            Assert.Contains("DiGi.Solar", solarMachine.SolarMachineDifference(MeasurementMachine(assemblyHash: "other")), StringComparison.Ordinal);

            Assert.Contains("ran on E", solarMachine.SolarMachineDifference(MeasurementMachine(dotNet: "E")), StringComparison.Ordinal);

            SolarMachine solarMachine_Empty = MeasurementMachine();
            solarMachine_Empty.Assemblies.Clear();
            Assert.NotNull(solarMachine_Empty.SolarMachineDifference(solarMachine_Empty));

            SolarMachine solarMachine_More = MeasurementMachine();
            solarMachine_More.Assemblies["SolarCalculator"] = "hash";
            Assert.Contains("SolarCalculator", solarMachine.SolarMachineDifference(solarMachine_More), StringComparison.Ordinal);
            Assert.Contains("SolarCalculator", solarMachine_More.SolarMachineDifference(solarMachine), StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies the whole way over files on two real solves: captured files become a set, one and four threads give the same bytes, a building without a model is listed and not lost, a finished tile is not solved again, and a failed solve is tried again. A changed tile, a label or tile of another run, a renamed folder, a radius beyond the capture and trial limits with a missing value are refused.
        /// <para>Medium test: two buildings are solved for a year, three times.</para>
        /// </summary>
        [MediumFact]
        public void NodeSolarMeasurement_Files()
        {
            string directory = Path.Combine(Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly())!, nameof(NodeSolarMeasurement_Files));
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }

            string directory_Captured = Path.Combine(directory, "captured");
            BuildingModel[] buildingModels = [GIS.PostgreSQL.Solar.xUnit.Facts.SolarFixture_Box("A", 0, 0, 10, 10, 10), GIS.PostgreSQL.Solar.xUnit.Facts.SolarFixture_Box("B", 15, 0, 10, 10, 20)];
            string text_Models = $"[{string.Join(",", buildingModels.Select(x => x.ToJsonObject()!.ToJsonString()))}]";
            text_Models.WriteText(Path.Combine(directory_Captured, "receivers.json"));
            text_Models.WriteText(Path.Combine(directory_Captured, "context.json"));
            GIS.PostgreSQL.Solar.xUnit.Facts.SolarFixture_EPWFile().ToJsonObject()!.ToJsonString().WriteText(Path.Combine(directory_Captured, "epw_7.json"));
            JsonSerializer.Serialize(new SolarCapture() { CountyId = 1, Radius_Max = 100, Tiles = [new SolarCaptureTile() { Index = 3, EPWFileId = 7, References = ["A", "B", "C"], FileNames_Receiver = ["receivers.json"], FileName_Context = "context.json" }] }).WriteText(Path.Combine(directory_Captured, "capture.json"));

            Assert.Throws<ArgumentException>(() => SolarMeasurement.Modify.Prepare(directory, [0, 101]));
            SolarMeasurement.Modify.Prepare(directory, [50, 0]);
            SolarMeasurementSet solarMeasurementSet = SolarMeasurement.Create.SolarMeasurementSet(directory, out string setHash);
            Assert.Equal([0, 50], solarMeasurementSet.Radii);

            string Solve(string label, int threadCount)
            {
                using StringWriter stringWriter = new();
                SolarMeasurement.Modify.Solve(directory, solarMeasurementSet, MeasurementMachine(label, setHash: setHash), threadCount, stringWriter);
                return stringWriter.ToString();
            }

            Assert.Contains("4 solved, 2 not solvable, 0 over the ceiling, 0 failed", Solve("a", 1), StringComparison.Ordinal);
            Solve("b", 4);
            Assert.Empty(Solve("a", 1));
            string path_A = Path.Combine(directory, "results", "a", "tile_00003.json.gz");
            string path_B = Path.Combine(directory, "results", "b", "tile_00003.json.gz");
            SolarTileSolve solarTileSolve_A = SolarMeasurement.Create.SolarTileSolve(path_A);
            Assert.Equal(solarTileSolve_A.Result.ToJsonObject()!.ToJsonString(), SolarMeasurement.Create.SolarTileSolve(path_B).Result.ToJsonObject()!.ToJsonString());

            SolarLabelComparison solarLabelComparison = SolarMeasurement.Create.SolarLabelComparison(directory, solarMeasurementSet, MeasurementMachine("a", setHash: setHash), MeasurementMachine("b", setHash: setHash), nodeSolarTolerances_Measurement, null);
            Assert.Equal(4, solarLabelComparison.Count_Compared);
            Assert.Empty(solarLabelComparison.Gaps);
            Assert.Equal(["C at 0 m: NotStarted, no reason given", "C at 50 m: NotStarted, no reason given"], solarLabelComparison.Failures_Both.Order(StringComparer.Ordinal));
            Assert.Equal(solarLabelComparison.StepCounts.Sum(), solarLabelComparison.StepCounts[0]);
            Assert.InRange(solarLabelComparison.StepCounts_Daylight[0], 0.4 * solarLabelComparison.StepCounts[0], 0.6 * solarLabelComparison.StepCounts[0]);

            string text_Report = SolarMeasurement.Create.ReportText(solarMeasurementSet, MeasurementMachine("a", setHash: setHash), [solarLabelComparison], nodeSolarTolerances_Measurement, nodeSolarTolerances_Measurement);
            Assert.Contains("0 gaps", text_Report, StringComparison.Ordinal);
            Assert.Contains("too few buildings to draw from", text_Report, StringComparison.Ordinal);

            // A copied or renamed folder must not compare a machine with itself, or with tiles of another run.
            SolarLabelComparison Compare(string label_Reference, string label) => SolarMeasurement.Create.SolarLabelComparison(directory, solarMeasurementSet, SolarMeasurement.Create.SolarMachine(directory, label_Reference), SolarMeasurement.Create.SolarMachine(directory, label), nodeSolarTolerances_Measurement, null);
            Assert.Equal(4, Compare("a", "b").Count_Compared);
            Assert.Throws<InvalidDataException>(() => Compare("a", "a"));
            Directory.Move(Path.Combine(directory, "results", "b"), Path.Combine(directory, "results", "d"));
            Assert.Throws<InvalidDataException>(() => Compare("a", "d"));
            Directory.Move(Path.Combine(directory, "results", "d"), Path.Combine(directory, "results", "b"));
            byte[] bytes_B = File.ReadAllBytes(path_B);
            File.Copy(path_A, path_B, true);
            Assert.Throws<InvalidDataException>(() => Compare("a", "b"));
            Assert.Throws<InvalidDataException>(() => Solve("b", 4));
            File.Delete(Path.Combine(directory, "results", "b", "machine.json"));
            Assert.Throws<InvalidDataException>(() => Solve("b", 4));
            File.WriteAllBytes(path_B, bytes_B);
            Assert.Empty(Solve("b", 4));

            // A tile the machine did not solve is a gap for each building and radius; a reference that is not whole is refused.
            File.Delete(path_B);
            Assert.Equal(6, Compare("a", "b").Gaps.Count);
            Assert.Throws<InvalidDataException>(() => Compare("b", "a"));

            // A solve that failed is tried again. The tile is given a failure it does not have, so the second solve has nothing to report.
            SolarTileOutcome[] solarTileOutcomes = [.. solarTileSolve_A.Outcomes.Select(x => new SolarTileOutcome() { Reference = x.Reference, Radius = x.Radius, Type = x.Type == "Solved" ? "Failed" : x.Type })];
            new SolarTileSolve(solarTileSolve_A.MachineHash, [.. solarTileOutcomes], solarTileSolve_A.Result).WriteSolarTileSolve(path_A);
            Assert.NotEmpty(Solve("a", 4));
            Assert.All(SolarMeasurement.Create.SolarTileSolve(path_A).Outcomes, x => Assert.NotEqual("Failed", x.Type));

            using (StringWriter stringWriter = new())
            {
                Assert.Throws<InvalidDataException>(() => SolarMeasurement.Modify.Solve(directory, solarMeasurementSet, MeasurementMachine("a", setHash: setHash, assemblyHash: "other"), 1, stringWriter));
            }

            "{}".WriteText(Path.Combine(directory, "set", "tile_00003.json.gz"));
            Assert.Throws<InvalidDataException>(() => Solve("c", 1));

            string path_Limits = Path.Combine(directory, "limits.json");
            const string text_Limits = """{"Percentile":0.99,"ShadingFactorSteps":2,"Visibility_Percentile":1e-9,"Visibility_Maximum":1e-6,"SurfaceValue_Percentile":1e-6,"SurfaceValue_Maximum":1e-3,"BuildingEnergy_Maximum":1e-3,"NearZero":1e-6}""";
            text_Limits.WriteText(path_Limits);
            Assert.Equal((2, 1e-6), (SolarMeasurement.Create.TrialTolerances(path_Limits).ShadingFactorSteps, SolarMeasurement.Create.TrialTolerances(path_Limits).NearZero));
            text_Limits.Replace("\"NearZero\":1e-6", "\"Near\":1", StringComparison.Ordinal).WriteText(path_Limits);
            Assert.Throws<JsonException>(() => SolarMeasurement.Create.TrialTolerances(path_Limits));
            text_Limits.Replace(",\"NearZero\":1e-6", string.Empty, StringComparison.Ordinal).WriteText(path_Limits);
            Assert.Throws<JsonException>(() => SolarMeasurement.Create.TrialTolerances(path_Limits));

            Directory.Delete(directory, true);
        }
    }
}
