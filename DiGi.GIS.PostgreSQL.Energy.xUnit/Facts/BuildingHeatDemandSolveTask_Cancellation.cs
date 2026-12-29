using DiGi.EPW.Classes;
using DiGi.GIS.Enums;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Energy.Classes;
using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.Energy.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Cancel smoke test of the batch calculation (DiGi-Organization/DiGi.GIS.Analytical#21): a batch of large buildings is cancelled a second after it has been read, while its first four are being calculated.
        /// <para>The run leaves with <see cref="OperationCanceledException"/> soon after the cancel, so the buildings in flight are not calculated to their end, and nothing is written, so there is no partial batch.</para>
        /// </summary>
        [MediumFact]
        public async Task BuildingHeatDemandSolveTask_Cancellation()
        {
            string? path = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "POL_MZ_Warszawa-Chopina.Intl.AP.123750_IMGW.epw");
            Assert.False(string.IsNullOrWhiteSpace(path));
            EPWFile? ePWFile = EPW.Modify.Read(path);
            Assert.NotNull(ePWFile);

            MemoryBuildingHeatDemandSolveTask memoryBuildingHeatDemandSolveTask = new(ePWFile)
            {
                PostgreSQLBuildingHeatDemandSolveOptions = new PostgreSQLBuildingHeatDemandSolveOptions() { MaxDegreeOfParallelism = 4 }
            };

            // Eight 960 m long houses, 40 m apart.
            for (int i = 0; i < 8; i++)
            {
                string reference = "R" + i;
                memoryBuildingHeatDemandSolveTask.BuildingModels.Add(HeatDemandSolve_BuildingModel(reference, 0, i * 40, 960, (i * 40) + 10));
                memoryBuildingHeatDemandSolveTask.Building2Ds.Add(HeatDemandSolve_Building2D(reference, 0, i * 40, 960, (i * 40) + 10));
                memoryBuildingHeatDemandSolveTask.Building2DCentroids.Add(new Building2DCentroid() { CountyId = 1, Reference = reference, X = heatDemandSolve_Origin.X + 480, Y = heatDemandSolve_Origin.Y + (i * 40) + 5 });
                memoryBuildingHeatDemandSolveTask.YearBuilts[reference] = (1975, YearBuiltSource.User, null);
            }

            using CancellationTokenSource cancellationTokenSource = new();

            Stopwatch stopwatch = new();
            memoryBuildingHeatDemandSolveTask.BuildingModelsRead = () =>
            {
                if (!stopwatch.IsRunning)
                {
                    stopwatch.Start();
                    cancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(1));
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => memoryBuildingHeatDemandSolveTask.RunAsync(cancellationTokenSource.Token));
            stopwatch.Stop();

            Assert.Empty(memoryBuildingHeatDemandSolveTask.Writes);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"Cancelled 1 s after the read, returned {stopwatch.Elapsed.TotalSeconds:0.0} s after it.");
        }
    }
}
