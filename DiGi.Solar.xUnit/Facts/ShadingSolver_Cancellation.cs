using DiGi.Solar.Classes;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a solve cancelled while it runs stops at its next sun direction instead of finishing the receivers it has started (DiGi-Organization/DiGi.Solar#17), and leaves no receiver with results.
        /// <para>The model is large enough that each receiver alone takes many times the bound.</para>
        /// </summary>
        [MediumFact]
        public void ShadingSolver_Cancellation()
        {
            // Sixty days of hours: enough sun directions that each receiver takes long, few enough that the work before the loop does not.
            ShadingModel shadingModel = CancellationShadingModel(60);
            DateTime[] dateTimes = [.. Enumerable.Range(0, 1440).Select(x => new DateTime(2026, 5, 1, 0, 0, 0).AddHours(x))];

            using CancellationTokenSource cancellationTokenSource = new();
            ShadingSolver shadingSolver = new(shadingModel, dateTimes) { ParallelOptions = new ParallelOptions() { CancellationToken = cancellationTokenSource.Token } };

            cancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(1));
            Stopwatch stopwatch = Stopwatch.StartNew();
            Assert.Throws<OperationCanceledException>(() => shadingSolver.Solve());
            stopwatch.Stop();

            List<ShadingElement>? receivers = shadingModel.GetShadingElements<ShadingElement>(shadingOnly: false);
            Assert.NotNull(receivers);
            Assert.All(receivers, x => Assert.False(shadingModel.TryGetShadingFactors(x, out Dictionary<DateTime, double>? shadingFactors) && shadingFactors is { Count: > 0 }));

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"Cancelled after 1 s, returned after {stopwatch.Elapsed.TotalSeconds:0.0} s.");
        }

        /// <summary>
        /// Tests that the ComputeSharp solver, cancelled while it runs, stops the same way as the CPU one (DiGi-Organization/DiGi.Solar#17). It returns at once on a machine without a supported GPU.
        /// </summary>
        [MediumFact]
        [SupportedOSPlatform("windows")]
        public void ComputeSharpShadingSolver_Cancellation()
        {
            if (!IsComputeSharpSupported(testOutputHelper))
            {
                testOutputHelper.WriteLine("Skipping ComputeSharpShadingSolver_Cancellation because ComputeSharp is not supported on this machine.");
                return;
            }

            ShadingModel shadingModel = CancellationShadingModel(60);
            DateTime[] dateTimes = [.. Enumerable.Range(0, 1440).Select(x => new DateTime(2026, 5, 1, 0, 0, 0).AddHours(x))];

            using CancellationTokenSource cancellationTokenSource = new();
            ComputeSharp.Classes.ShadingSolver shadingSolver = new(shadingModel, new ShadingSolverOptions() { TimeSeries = new Core.Classes.DateTimeCollection(dateTimes) }) { ParallelOptions = new ParallelOptions() { CancellationToken = cancellationTokenSource.Token } };

            cancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(1));
            Stopwatch stopwatch = Stopwatch.StartNew();
            Assert.Throws<OperationCanceledException>(() => shadingSolver.Solve());
            stopwatch.Stop();

            testOutputHelper.WriteLine($"Cancelled after 1 s, returned after {stopwatch.Elapsed.TotalSeconds:0.0} s.");
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"Cancelled after 1 s, returned after {stopwatch.Elapsed.TotalSeconds:0.0} s.");
        }

        /// <summary>
        /// Tests that view factors cancelled while they run stop at the next view patch instead of finishing the receivers started (DiGi-Organization/DiGi.Solar#17).
        /// </summary>
        [MediumFact]
        public void ViewFactorResults_Cancellation()
        {
            ShadingModel shadingModel = CancellationShadingModel(60);

            using CancellationTokenSource cancellationTokenSource = new();
            ParallelOptions parallelOptions = new() { CancellationToken = cancellationTokenSource.Token };

            cancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(1));
            Stopwatch stopwatch = Stopwatch.StartNew();
            Assert.Throws<OperationCanceledException>(() => shadingModel.ViewFactorResults(null, Core.Constants.Tolerance.Distance, 6, 24, parallelOptions));
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"Cancelled after 1 s, returned after {stopwatch.Elapsed.TotalSeconds:0.0} s.");
        }
    }
}
