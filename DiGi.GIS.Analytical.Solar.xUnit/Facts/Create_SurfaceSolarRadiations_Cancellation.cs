using DiGi.EPW.Classes;
using DiGi.Geometry.Spatial.Classes;
using DiGi.Solar.Classes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace DiGi.GIS.Analytical.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the token of <c>SurfaceSolarRadiations</c> (DiGi-Organization/DiGi.Solar#17): a token never cancelled changes nothing in the stored form, and a cancelled one stops the solve.
        /// </summary>
        [MediumFact]
        public void Create_SurfaceSolarRadiations_Cancellation()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();

            // One fixture, copied: a fixture built twice carries new component identifiers, so its surfaces would differ by reference alone.
            (ShadingModel shadingModel, Dictionary<string, Vector3D> normals) = SolarFixture_IsolatedShadingModel(SolarFixture_LShape());

            ShadingModel shadingModel_Default = new(shadingModel);
            List<GIS.Classes.SurfaceSolarRadiation>? surfaceSolarRadiations_Default = shadingModel_Default.SurfaceSolarRadiations(normals, ePWFile, Create.SolarShadingSolverOptions());
            Assert.NotNull(surfaceSolarRadiations_Default);
            Assert.NotEmpty(surfaceSolarRadiations_Default);

            using CancellationTokenSource cancellationTokenSource = new();

            ShadingModel shadingModel_Token = new(shadingModel);
            Stopwatch stopwatch = Stopwatch.StartNew();
            List<GIS.Classes.SurfaceSolarRadiation>? surfaceSolarRadiations_Token = shadingModel_Token.SurfaceSolarRadiations(normals, ePWFile, Create.SolarShadingSolverOptions(), null, cancellationTokenSource.Token);
            stopwatch.Stop();

            Assert.NotNull(surfaceSolarRadiations_Token);
            Assert.Equal(surfaceSolarRadiations_Default.ConvertAll(x => Core.Convert.ToSystem_String(x)), surfaceSolarRadiations_Token.ConvertAll(x => Core.Convert.ToSystem_String(x)));

            // Half way through the time the same solve has just taken.
            cancellationTokenSource.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, stopwatch.ElapsedMilliseconds / 2)));

            ShadingModel shadingModel_Cancelled = new(shadingModel);
            Assert.ThrowsAny<OperationCanceledException>(() => shadingModel_Cancelled.SurfaceSolarRadiations(normals, ePWFile, Create.SolarShadingSolverOptions(), null, cancellationTokenSource.Token));
        }
    }
}
