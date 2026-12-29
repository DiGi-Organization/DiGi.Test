using DiGi.Analytical.Building.Classes;
using DiGi.EPW.Classes;
using DiGi.GIS.PostgreSQL.Solar.Compute;
using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.Analytical.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Cancel smoke test of the batch solve (DiGi-Organization/DiGi.Solar#17): a batch of buildings that all see each other is cancelled while its first jobs are being solved.
        /// <para>The call leaves with <see cref="OperationCanceledException"/> within a second of the cancel, so the jobs in flight stop inside the receiver they are on (finishing it took about 1.5 s here), and it returns no outcomes, so there is no partial batch to store.</para>
        /// </summary>
        [MediumFact]
        public void BuildingSolarRadiationSolveOutcomes_Cancellation()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();

            // 900 towers of different heights, 15 m apart: every job casts with all of the others, so one job alone takes far longer than the bound.
            List<BuildingModel> buildingModels = [];
            for (int i = 0; i < 30; i++)
            {
                for (int j = 0; j < 30; j++)
                {
                    buildingModels.Add(SolarFixture_Box($"R{i}_{j}", i * 15, j * 15, 10, 10, 8 + (((i * 7) + (j * 3)) % 20)));
                }
            }

            List<(BuildingModel BuildingModel, double XMin, double YMin, double XMax, double YMax)> neighbours = buildingModels.ConvertAll(SolarFixture_Neighbour);

            List<BuildingSolarRadiationSolveJob> buildingSolarRadiationSolveJobs = [];
            for (int i = 0; i < 8; i++)
            {
                Dictionary<string, Vector3D>? normals = buildingModels[i].SolarReceiverNormals();
                Assert.NotNull(normals);

                buildingSolarRadiationSolveJobs.Add(new BuildingSolarRadiationSolveJob(buildingModels[i], "R" + i, normals, 1000, 1, 7, ePWFile));
            }

            using CancellationTokenSource cancellationTokenSource = new();
            cancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(5));

            Stopwatch stopwatch = Stopwatch.StartNew();
            Assert.ThrowsAny<OperationCanceledException>(() => buildingSolarRadiationSolveJobs.BuildingSolarRadiationSolveOutcomes(neighbours, 32_000, maxDegreeOfParallelism: 4, cancellationToken: cancellationTokenSource.Token));
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(6), $"Cancelled after 5 s, returned after {stopwatch.Elapsed.TotalSeconds:0.0} s.");
        }
    }
}
