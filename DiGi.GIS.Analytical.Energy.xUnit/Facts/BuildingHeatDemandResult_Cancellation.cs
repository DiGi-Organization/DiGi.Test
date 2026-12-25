using DiGi.Analytical.Building.Classes;
using DiGi.EPW.Classes;
using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.Analytical.Energy.Classes;
using DiGi.GIS.Classes;
using DiGi.GIS.Enums;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Regulation = DiGi.Analytical.Building.Regulation;

namespace DiGi.GIS.Analytical.Energy.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the token of <see cref="Create.BuildingHeatDemandResult"/> (DiGi-Organization/DiGi.GIS.Analytical#21): a token never cancelled changes nothing in the result, and a cancel at any point of the calculation stops it within a second.
        /// <para>The building is large - 11 storeys on a 480 m front, several seconds to calculate - so the points fall in the sun series, the opening generation, the climate and the engine.</para>
        /// </summary>
        [MediumFact]
        public void BuildingHeatDemandResult_Cancellation()
        {
            const int bays = 40;
            const ushort storeys = 11;

            List<Point2D> point2Ds = [];
            for (int i = 0; i <= bays; i++)
            {
                point2Ds.Add(new Point2D(heatDemandAssembly_Origin.X + (i * 12), heatDemandAssembly_Origin.Y + (i % 2 == 0 ? 0 : 0.5)));
            }

            point2Ds.Add(new Point2D(heatDemandAssembly_Origin.X + (bays * 12), heatDemandAssembly_Origin.Y + 10));
            point2Ds.Add(new Point2D(heatDemandAssembly_Origin.X, heatDemandAssembly_Origin.Y + 10));

            PolygonalFace3D? polygonalFace3D = Geometry.Spatial.Create.PolygonalFace3D(Geometry.Spatial.Create.Plane(0.0)!, [.. point2Ds]);
            Assert.NotNull(polygonalFace3D);

            BuildingModel? buildingModel = DiGi.GIS.Analytical.Create.BuildingModel(polygonalFace3D, storeys, 3.0);
            Assert.NotNull(buildingModel);
            Assert.True(DiGi.GIS.Analytical.Modify.UpdateBuildingInformation(buildingModel));

            PolygonalFace2D? polygonalFace2D = Geometry.Planar.Create.PolygonalFace2D([.. point2Ds]);
            Assert.NotNull(polygonalFace2D);
            Building2D building2D = new(Guid.NewGuid(), "B11", polygonalFace2D, storeys, null, BuildingGeneralFunction.residential_buildings, [BuildingSpecificFunction.multi_family_building]);

            EPWFile ePWFile = HeatDemandAssembly_EPWFile();
            HeatDemandInput heatDemandInput = new(new OpeningGenerationInput(1975, YearBuiltSource.User, null, Regulation.Enums.ClimateZone.III, null, null), null, "test", 1465, WeatherSourceType.EPW, "16");
            HeatDemandContext heatDemandContext = new(Regulation.Query.EmbeddedConstructionLibrary_PL(), Regulation.Create.OpeningSizeLibrary_PL(), DiGi.GIS.Analytical.Query.EmbeddedClimateZoneMap_PL(), null);

            BuildingHeatDemandResult? Calculate(CancellationToken cancellationToken)
            {
                return buildingModel.BuildingHeatDemandResult(building2D, buildingModel.BuildingInformation, heatDemandInput, null, null, ePWFile, heatDemandContext, cancellationToken: cancellationToken);
            }

            BuildingHeatDemandResult? buildingHeatDemandResult = Calculate(CancellationToken.None);
            Assert.NotNull(buildingHeatDemandResult);

            using CancellationTokenSource cancellationTokenSource = new();

            Stopwatch stopwatch = Stopwatch.StartNew();
            BuildingHeatDemandResult? buildingHeatDemandResult_Token = Calculate(cancellationTokenSource.Token);
            TimeSpan timeSpan_Full = stopwatch.Elapsed;

            Assert.NotNull(buildingHeatDemandResult_Token);
            Assert.Equal(Core.Convert.ToSystem_String(buildingHeatDemandResult), Core.Convert.ToSystem_String(buildingHeatDemandResult_Token));

            List<string> lines = [$"Full calculation: {timeSpan_Full.TotalSeconds:0.00} s."];
            double latency_Max = 0;
            foreach (double fraction in new double[] { 0.05, 0.2, 0.35, 0.5, 0.65 })
            {
                TimeSpan timeSpan_Cancel = timeSpan_Full * fraction;

                using CancellationTokenSource cancellationTokenSource_Cancelled = new();
                cancellationTokenSource_Cancelled.CancelAfter(timeSpan_Cancel);

                stopwatch.Restart();
                Assert.ThrowsAny<OperationCanceledException>(() => Calculate(cancellationTokenSource_Cancelled.Token));
                double latency = (stopwatch.Elapsed - timeSpan_Cancel).TotalSeconds;

                latency_Max = Math.Max(latency_Max, latency);
                lines.Add($"Cancelled at {timeSpan_Cancel.TotalSeconds:0.00} s, returned {latency:0.00} s later.");
            }

            Assert.True(latency_Max < 1.0, string.Join(" ", lines));
        }
    }
}
