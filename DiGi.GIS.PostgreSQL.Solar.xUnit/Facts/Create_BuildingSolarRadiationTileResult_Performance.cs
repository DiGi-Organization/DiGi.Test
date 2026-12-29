using DiGi.EPW.Classes;
using DiGi.GIS.Analytical.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using DiGi.GIS.PostgreSQL.Solar.Compute;
using BuildingModel = DiGi.Analytical.Building.Classes.BuildingModel;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Measures what solving through a tile costs over the bare job solve: a block of 100 boxes, 12 m apart, at radius 50 m. The tile is built (cloning every model) and solved by the entry; the jobs are solved directly. Three rounds after one warm-up, written to <c>Solar_TileResult.txt</c> of the reports folder; the results must be equal and the entry must end within a limit far above the measured time (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [LongFact]
        public void Create_BuildingSolarRadiationTileResult_Performance()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();
            List<BuildingModel> buildingModels = [];
            for (int i = 0; i < 100; i++)
            {
                buildingModels.Add(SolarFixture_Box("R" + i, i % 10 * 22, i / 10 * 22, 10, 10, 8 + (i % 5 * 3)));
            }

            List<(BuildingModel BuildingModel, double XMin, double YMin, double XMax, double YMax)> neighbours = [.. buildingModels.Select(SolarFixture_Neighbour)];
            List<BuildingSolarRadiationSolveJob> buildingSolarRadiationSolveJobs = [];
            for (int i = 0; i < buildingModels.Count; i++)
            {
                buildingSolarRadiationSolveJobs.Add(new BuildingSolarRadiationSolveJob(buildingModels[i], "R" + i, buildingModels[i].SolarReceiverNormals()!, 50, 1, 7, ePWFile));
            }

            BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions = new() { Radii = [50] };

            List<string> lines = [];
            for (int round = 0; round < 4; round++)
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes = buildingSolarRadiationSolveJobs.BuildingSolarRadiationSolveOutcomes(neighbours, 32_000);
                long milliseconds_Jobs = stopwatch.ElapsedMilliseconds;

                stopwatch.Restart();
                BuildingSolarRadiationTile buildingSolarRadiationTile = SolarFixture_Tile(buildingModels, buildingModels);
                long milliseconds_Tile = stopwatch.ElapsedMilliseconds;

                stopwatch.Restart();
                BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, buildingSolarRadiationSolveOptions);
                long milliseconds_Entry = stopwatch.ElapsedMilliseconds;

                Assert.True(milliseconds_Entry < 180_000, "the tile of 100 buildings took " + milliseconds_Entry + " ms");

                Assert.NotNull(buildingSolarRadiationTileResult);
                Assert.Equal(buildingSolarRadiationSolveOutcomes.Select(x => Core.Convert.ToSystem_String(x.BuildingSolarRadiationResult)), SolarFixture_Strings(buildingSolarRadiationTileResult));

                // The first round warms up the JIT and is not reported.
                if (round != 0)
                {
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "round {0}: job solve {1} ms, tile construction {2} ms, entry {3} ms", round, milliseconds_Jobs, milliseconds_Tile, milliseconds_Entry));
                }
            }

            File.WriteAllLines(Path.Combine(Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly())!, "Solar_TileResult.txt"), lines);
        }
    }
}
