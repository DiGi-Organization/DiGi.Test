using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Enums;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a footprint crossing a cell boundary is split between the cells without double counting, and counted once, in the cell holding its interior point (DiGi.GIS.PostgreSQL#128).
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureResults_FootprintOnCellBoundary_SplitsAreaAndCountsOnce()
        {
            // 996..1006 across the boundary at 1000: 40 m² left, 60 m² right.
            OpenBuildingMatchItem openBuildingMatchItem = OpenBuildingPlanningMeasure_Item("b1", OpenBuildingPlanningMeasure_Box(996, 500, 10, 10));

            List<OpenBuildingPlanningMeasureResult> openBuildingPlanningMeasureResults = OpenBuildingPlanningMeasure_Compute([openBuildingMatchItem], OpenBuildingPlanningMeasure_Box(0, 0, 3000, 2000), cellSizes: [1000]);

            OpenBuildingPlanningMeasureResult county = Assert.Single(openBuildingPlanningMeasureResults, x => x.UnitType == PlanningMeasureUnitType.County);
            Assert.Equal(100, county.FootprintArea, 6);
            Assert.Equal(1L, county.BuildingCount);

            List<OpenBuildingPlanningMeasureResult> cells = openBuildingPlanningMeasureResults.FindAll(x => x.UnitType == PlanningMeasureUnitType.GridCell);
            Assert.Equal(2, cells.Count);
            Assert.Equal(40, cells[0].FootprintArea, 6);
            Assert.Equal(0L, cells[0].BuildingCount);
            Assert.Equal(60, cells[1].FootprintArea, 6);
            Assert.Equal(1L, cells[1].BuildingCount);
            Assert.All(cells, x => Assert.Equal(1000000, x.UnitArea, 6));
        }

        /// <summary>
        /// Verifies grid cell ownership at a county edge: a cell whose centre lies outside every county part is kept by the lowest-numbered part it overlaps, so no footprint is lost, and two groups never both produce a cell.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureResults_BorderCells_OwnedOnce()
        {
            // Parts 1 and 2 meet at x = 400; the cell 0..1000 has its centre (500, 500) in part 2, the cell 1000..2000 in neither.
            Dictionary<int, NetTopologySuite.Geometries.Geometry> geometries_County = new()
            {
                [1] = OpenBuildingPlanningMeasure_Box(0, 0, 400, 1000),
                [2] = OpenBuildingPlanningMeasure_Box(400, 0, 700, 1000),
            };

            List<OpenBuildingMatchItem> openBuildingMatchItems =
            [
                OpenBuildingPlanningMeasure_Item("b1", OpenBuildingPlanningMeasure_Box(100, 100, 10, 10)),
                OpenBuildingPlanningMeasure_Item("b2", OpenBuildingPlanningMeasure_Box(1050, 100, 10, 10)),
            ];

            List<OpenBuildingPlanningMeasureResult> openBuildingPlanningMeasureResults_1 = Query.OpenBuildingPlanningMeasureResults(openBuildingMatchItems, "osm", null, geometries_County, [1], null, null, [1000], 0, 500)!;
            List<OpenBuildingPlanningMeasureResult> openBuildingPlanningMeasureResults_2 = Query.OpenBuildingPlanningMeasureResults(openBuildingMatchItems, "osm", null, geometries_County, [2], null, null, [1000], 0, 500)!;

            Assert.DoesNotContain(openBuildingPlanningMeasureResults_1, x => x.UnitType == PlanningMeasureUnitType.GridCell);
            Assert.Equal(2, openBuildingPlanningMeasureResults_2.Count(x => x.UnitType == PlanningMeasureUnitType.GridCell));
            Assert.Equal(2L, openBuildingPlanningMeasureResults_2.Where(x => x.UnitType == PlanningMeasureUnitType.GridCell).Sum(x => x.BuildingCount));
            Assert.Equal(2, Assert.Single(openBuildingPlanningMeasureResults_2, x => x.UnitType == PlanningMeasureUnitType.County).CountyId);
        }

        /// <summary>
        /// Verifies the nearest-building distances: 0 for touching and for overlapping footprints, the edge-to-edge gap for separate ones, and the search cap on either side of it.
        /// </summary>
        [Fact]
        public void NearestDistances_TouchingOverlappingSeparateAndCap()
        {
            List<NetTopologySuite.Geometries.Geometry?> geometries =
            [
                OpenBuildingPlanningMeasure_Box(0, 0, 10, 10),
                OpenBuildingPlanningMeasure_Box(10, 0, 10, 10),
                OpenBuildingPlanningMeasure_Box(100, 0, 10, 10),
                OpenBuildingPlanningMeasure_Box(105, 5, 10, 10),
                OpenBuildingPlanningMeasure_Box(300, 0, 10, 10),
                OpenBuildingPlanningMeasure_Box(315, 0, 10, 10),
                OpenBuildingPlanningMeasure_Box(600, 0, 10, 10),
                null,
            ];

            List<double>? distances = Query.NearestDistances(geometries, 100);
            Assert.NotNull(distances);
            Assert.Equal(0, distances[0], 9);
            Assert.Equal(0, distances[1], 9);
            Assert.Equal(0, distances[2], 9);
            Assert.Equal(0, distances[3], 9);
            Assert.Equal(5, distances[4], 9);
            Assert.Equal(5, distances[5], 9);
            Assert.True(double.IsPositiveInfinity(distances[6]));
            Assert.True(double.IsNaN(distances[7]));

            // A neighbour exactly at the cap is inside it.
            List<NetTopologySuite.Geometries.Geometry?> geometries_Cap = [OpenBuildingPlanningMeasure_Box(0, 0, 10, 10), OpenBuildingPlanningMeasure_Box(40, 0, 10, 10)];
            Assert.Equal(30, Query.NearestDistances(geometries_Cap, 30)![0], 9);
            Assert.True(double.IsPositiveInfinity(Query.NearestDistances(geometries_Cap, 29.999)![0]));

            Assert.Null(Query.NearestDistances(null, 100));
            Assert.Null(Query.NearestDistances(geometries, 0));
        }

        /// <summary>
        /// Verifies that the widening search window does not stop at the first envelope it meets: a footprint whose envelope is within the first window but which is itself far away loses to a nearer one found later.
        /// </summary>
        [Fact]
        public void NearestDistances_EnvelopeNearButGeometryFar_TakesTheNearerOne()
        {
            // A thin sloping strip: its envelope reaches the square's surroundings, the strip itself stays about 49 m away.
            NetTopologySuite.Geometries.Geometry geometry_Strip = new NetTopologySuite.Geometries.GeometryFactory().CreatePolygon(
            [
                new NetTopologySuite.Geometries.Coordinate(15, 110),
                new NetTopologySuite.Geometries.Coordinate(115, 10),
                new NetTopologySuite.Geometries.Coordinate(116, 11),
                new NetTopologySuite.Geometries.Coordinate(16, 111),
                new NetTopologySuite.Geometries.Coordinate(15, 110),
            ]);

            List<NetTopologySuite.Geometries.Geometry?> geometries =
            [
                OpenBuildingPlanningMeasure_Box(0, 0, 10, 10),
                geometry_Strip,
                OpenBuildingPlanningMeasure_Box(30, 0, 10, 10),
            ];

            Assert.Equal(20, Query.NearestDistances(geometries, 500)![0], 9);
        }

        /// <summary>
        /// Verifies the scope-edge censoring: a footprint closer to the edge of the scope than to its neighbour is left out of the distances, one that touches its neighbour is not, and an isolated one far from the edge enters at the cap.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureResults_ScopeEdge_CensorsDistances()
        {
            List<OpenBuildingMatchItem> openBuildingMatchItems =
            [
                // 5 m from the edge, neighbour 35 m away: censored.
                OpenBuildingPlanningMeasure_Item("edge", OpenBuildingPlanningMeasure_Box(5, 500, 10, 10)),
                OpenBuildingPlanningMeasure_Item("inner", OpenBuildingPlanningMeasure_Box(50, 500, 10, 10)),
                // Touching each other on the edge: a distance of 0 cannot be beaten from outside.
                OpenBuildingPlanningMeasure_Item("touching_1", OpenBuildingPlanningMeasure_Box(0, 800, 10, 10)),
                OpenBuildingPlanningMeasure_Item("touching_2", OpenBuildingPlanningMeasure_Box(10, 800, 10, 10)),
                // Nothing within the 100 m cap, more than 100 m from every edge.
                OpenBuildingPlanningMeasure_Item("isolated", OpenBuildingPlanningMeasure_Box(500, 200, 10, 10)),
            ];

            NetTopologySuite.Geometries.Geometry geometry_County = OpenBuildingPlanningMeasure_Box(0, 0, 1000, 1000);

            OpenBuildingPlanningMeasureResult county = Assert.Single(OpenBuildingPlanningMeasure_Compute(openBuildingMatchItems, geometry_County, geometry_Scope: geometry_County, maxSearchDistance: 100), x => x.UnitType == PlanningMeasureUnitType.County);

            Assert.Equal(5L, county.BuildingCount);
            Assert.Equal(1L, county.NearestEdgeCount);
            Assert.Equal(4L, county.NearestCount);
            Assert.Equal(2L, county.NearestZeroCount);
            Assert.Equal(1L, county.NearestBeyondCount);
            Assert.NotNull(county.NearestHistogram);
            Assert.Equal(Constants.OpenBuildingPlanningMeasure.NearestDistanceBounds.Count + 1, county.NearestHistogram.Count);
            Assert.Equal(2L, county.NearestHistogram[0]);
            Assert.Equal(1L, county.NearestHistogram[^1]);
            Assert.Equal(4L, county.NearestHistogram.Sum());
            // 0, 0, 35, 100 (the cap).
            Assert.Equal(17.5, county.NearestMedian!.Value, 9);
            // Without the touching pair: 35 and the cap.
            Assert.Equal(67.5, county.NearestNonTouchingMedian!.Value, 9);
        }

        /// <summary>
        /// Verifies that a footprint crossing a municipality boundary is filed by its interior point - not its centroid, which lies outside an L-shaped footprint - and that its area is split between the municipalities.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureResults_Municipality_FiledByInteriorPoint()
        {
            NetTopologySuite.Geometries.Geometry geometry_L = OpenBuildingPlanningMeasure_Box(480, 100, 40, 40).Difference(OpenBuildingPlanningMeasure_Box(490, 110, 40, 40));
            OpenBuildingMatchItem openBuildingMatchItem = OpenBuildingPlanningMeasure_Item("b1", geometry_L);

            Dictionary<int, NetTopologySuite.Geometries.Geometry> geometries_Municipality = new()
            {
                [11] = OpenBuildingPlanningMeasure_Box(0, 0, 500, 1000),
                [12] = OpenBuildingPlanningMeasure_Box(500, 0, 500, 1000),
            };

            List<OpenBuildingPlanningMeasureResult> municipalities = OpenBuildingPlanningMeasure_Compute([openBuildingMatchItem], OpenBuildingPlanningMeasure_Box(0, 0, 1000, 1000), geometries_Municipality: geometries_Municipality).FindAll(x => x.UnitType == PlanningMeasureUnitType.Municipality);

            Assert.Equal(2, municipalities.Count);
            Assert.Equal(1L, municipalities.Sum(x => x.BuildingCount));
            Assert.Equal(geometry_L.Area, municipalities.Sum(x => x.FootprintArea), 6);

            int unitId = geometry_L.InteriorPoint.X < 500 ? 11 : 12;
            Assert.Equal(1L, Assert.Single(municipalities, x => x.UnitId == unitId).BuildingCount);
        }

        /// <summary>
        /// Verifies that a cell reaching outside the scope carries the covered share, and that footprints below the minimum area are neither counted nor anybody's neighbour.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasureResults_CoverageAndMinArea()
        {
            List<OpenBuildingMatchItem> openBuildingMatchItems =
            [
                OpenBuildingPlanningMeasure_Item("large_1", OpenBuildingPlanningMeasure_Box(100, 500, 10, 10)),
                OpenBuildingPlanningMeasure_Item("small", OpenBuildingPlanningMeasure_Box(115, 500, 2, 2)),
                OpenBuildingPlanningMeasure_Item("large_2", OpenBuildingPlanningMeasure_Box(150, 500, 10, 10)),
            ];

            NetTopologySuite.Geometries.Geometry geometry_County = OpenBuildingPlanningMeasure_Box(0, 0, 600, 1000);

            List<OpenBuildingPlanningMeasureResult> openBuildingPlanningMeasureResults = OpenBuildingPlanningMeasure_Compute(openBuildingMatchItems, geometry_County, geometry_Scope: geometry_County, cellSizes: [1000], minArea: 10);

            OpenBuildingPlanningMeasureResult cell = Assert.Single(openBuildingPlanningMeasureResults, x => x.UnitType == PlanningMeasureUnitType.GridCell);
            Assert.Equal(0.6, cell.Coverage, 9);
            Assert.Equal(2L, cell.BuildingCount);
            Assert.Equal(200, cell.FootprintArea, 6);
            // Without the small one the two large footprints are 40 m apart.
            Assert.Equal(40, cell.NearestMedian!.Value, 9);
        }

        /// <summary>
        /// Verifies the significance rule just inside and just outside each of its two thresholds, and where BDOT10k has no building (paper 01 §4.6).
        /// </summary>
        [Fact]
        public void IsSignificantAreaDifference_Thresholds()
        {
            // 1 km cell: 0.5 percentage point is 5000 m². Relative threshold first.
            Assert.False(Query.IsSignificantAreaDifference(100000, 110000, 1000000));
            Assert.True(Query.IsSignificantAreaDifference(100000, 110001, 1000000));
            Assert.True(Query.IsSignificantAreaDifference(100000, 89999, 1000000));

            // Area share threshold.
            Assert.False(Query.IsSignificantAreaDifference(10000, 15000, 1000000));
            Assert.True(Query.IsSignificantAreaDifference(10000, 15001, 1000000));

            // No BDOT10k building: only the share of the cell.
            Assert.False(Query.IsSignificantAreaDifference(0, 5000, 1000000));
            Assert.True(Query.IsSignificantAreaDifference(0, 5001, 1000000));

            Assert.False(Query.IsSignificantAreaDifference(0, 5001, 0));
        }

        /// <summary>
        /// Verifies the comparison with BDOT10k: a unit only one side fills is compared against zero, a county part a dataset was not computed for is left out, and partly covered units only appear on request.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningDifferenceResults_JoinsPerUnit()
        {
            NetTopologySuite.Geometries.Geometry geometry_County = OpenBuildingPlanningMeasure_Box(0, 0, 3000, 1000);

            List<OpenBuildingPlanningMeasureResult> openBuildingPlanningMeasureResults =
            [
                .. OpenBuildingPlanningMeasure_Compute([OpenBuildingPlanningMeasure_Item("b1", OpenBuildingPlanningMeasure_Box(100, 100, 100, 100))], geometry_County, cellSizes: [1000], datasetKey: Constants.OpenBuildingPlanningMeasure.DatasetKey_BDOT10k),
                .. OpenBuildingPlanningMeasure_Compute([OpenBuildingPlanningMeasure_Item("d1", OpenBuildingPlanningMeasure_Box(1100, 100, 100, 100))], geometry_County, cellSizes: [1000], datasetKey: "osm"),
            ];

            List<OpenBuildingPlanningDifferenceResult>? openBuildingPlanningDifferenceResults = Query.OpenBuildingPlanningDifferenceResults(openBuildingPlanningMeasureResults);
            Assert.NotNull(openBuildingPlanningDifferenceResults);

            List<OpenBuildingPlanningDifferenceResult> cells = openBuildingPlanningDifferenceResults.FindAll(x => x.Dataset!.UnitType == PlanningMeasureUnitType.GridCell);
            Assert.Equal(2, cells.Count);
            Assert.Equal(-10000, cells[0].AreaDifference, 6);
            Assert.Equal(-1.0, cells[0].RelativeDifference!.Value, 9);
            Assert.Equal(-0.01, cells[0].ShareDifference, 9);
            Assert.True(cells[0].IsSignificant);
            Assert.Equal(0L, cells[0].Dataset!.BuildingCount);
            Assert.Equal(10000, cells[1].AreaDifference, 6);
            Assert.Null(cells[1].RelativeDifference);
            Assert.True(cells[1].IsSignificant);

            // BDOT10k computed for county 2 only: nothing of county 1 is compared.
            List<OpenBuildingPlanningMeasureResult> openBuildingPlanningMeasureResults_Other =
            [
                .. openBuildingPlanningMeasureResults.FindAll(x => x.DatasetKey == "osm"),
                OpenBuildingPlanningMeasure_Row(2, Constants.OpenBuildingPlanningMeasure.DatasetKey_BDOT10k, coverage: 1),
            ];
            Assert.Empty(Query.OpenBuildingPlanningDifferenceResults(openBuildingPlanningMeasureResults_Other)!);

            List<OpenBuildingPlanningMeasureResult> openBuildingPlanningMeasureResults_Partial =
            [
                OpenBuildingPlanningMeasure_Row(1, Constants.OpenBuildingPlanningMeasure.DatasetKey_BDOT10k, coverage: 0.5),
                OpenBuildingPlanningMeasure_Row(1, "osm", coverage: 0.5),
            ];
            Assert.Empty(Query.OpenBuildingPlanningDifferenceResults(openBuildingPlanningMeasureResults_Partial)!);
            Assert.Single(Query.OpenBuildingPlanningDifferenceResults(openBuildingPlanningMeasureResults_Partial, includePartial: true)!);

            Assert.Null(Query.OpenBuildingPlanningDifferenceResults(null));
        }

        /// <summary>
        /// Verifies that the roof area of a CityGML building is measured in the plane of the roof - a 45° roof over a 10 m square has √2 times its area - and that the LoD2 sums pair it with the footprint of the same building.
        /// </summary>
        [Fact]
        public void RoofArea_PitchedRoof_ExceedsFootprint()
        {
            Polygon3D? polygon3D = Geometry.Spatial.Create.Polygon3D([new Point3D(0, 0, 3), new Point3D(10, 0, 3), new Point3D(10, 10, 13), new Point3D(0, 10, 13)]);
            Assert.NotNull(polygon3D);

            PolygonalFace3D? polygonalFace3D = Geometry.Spatial.Create.PolygonalFace3D(polygon3D);
            Assert.NotNull(polygonalFace3D);

            CityGML.Classes.Building building = new("b1", 1, [new CityGML.Classes.RoofSurface("r1", polygonalFace3D)]);

            double? roofArea = Query.RoofArea(building);
            Assert.NotNull(roofArea);
            Assert.Equal(100 * Math.Sqrt(2), roofArea.Value, 6);

            Assert.Null(Query.RoofArea(new CityGML.Classes.Building("b2", 1, [])));
            Assert.Null(Query.RoofArea(null));

            Dictionary<(int CountyId, string Key), double> roofAreas_LoD2 = new() { [(1, "b1")] = roofArea.Value };
            List<OpenBuildingMatchItem> openBuildingMatchItems =
            [
                OpenBuildingPlanningMeasure_Item("b1", OpenBuildingPlanningMeasure_Box(100, 100, 10, 10)),
                OpenBuildingPlanningMeasure_Item("b2", OpenBuildingPlanningMeasure_Box(200, 100, 10, 10)),
            ];

            OpenBuildingPlanningMeasureResult county = Assert.Single(OpenBuildingPlanningMeasure_Compute(openBuildingMatchItems, OpenBuildingPlanningMeasure_Box(0, 0, 1000, 1000), roofAreas_LoD2: roofAreas_LoD2));
            Assert.Equal(200, county.FootprintArea, 6);
            Assert.Equal(1L, county.LoD2BuildingCount);
            Assert.Equal(100, county.LoD2FootprintArea, 6);
            Assert.Equal(roofArea.Value, county.LoD2RoofArea, 9);
        }

        /// <summary>
        /// Verifies that the options and the result types survive serialization and copying.
        /// </summary>
        [Fact]
        public void OpenBuildingPlanningMeasure_Serialization()
        {
            PostgreSQLOpenBuildingPlanningMeasureTaskOptions postgreSQLOpenBuildingPlanningMeasureTaskOptions = new()
            {
                BoundingBox2D = new BoundingBox2D(new Point2D(1, 2), new Point2D(3, 4)),
                CellSizes = [1000],
                CountyIds = [7],
                DatasetKeys = ["osm"],
                MaxSearchDistance = 250,
                MinAreas = [0, 20],
                Persist = false,
            };
            Core.xUnit.Query.SerializationCheck(postgreSQLOpenBuildingPlanningMeasureTaskOptions);

            PostgreSQLOpenBuildingPlanningMeasureTaskOptions copy = new(postgreSQLOpenBuildingPlanningMeasureTaskOptions);
            Assert.NotSame(postgreSQLOpenBuildingPlanningMeasureTaskOptions.BoundingBox2D, copy.BoundingBox2D);
            Assert.Equal(3, copy.BoundingBox2D!.Max.X);
            Assert.Equal([1000], copy.CellSizes!);
            Assert.Equal([7], copy.CountyIds!);
            Assert.Equal(["osm"], copy.DatasetKeys!);
            Assert.Equal(250, copy.MaxSearchDistance);
            Assert.Equal([0, 20], copy.MinAreas!.OrderBy(x => x));
            Assert.False(copy.Persist);

            OpenBuildingPlanningMeasureResult openBuildingPlanningMeasureResult = new(1, "osm", 3, PlanningMeasureUnitType.GridCell, null, 1000, 5, 6, 10, 500, 1000000, 0.5, 4, 400, 3, 1, 1, 2, 5.5, 0, 9, 12, [2, 0, 1], 1, 100, 141, new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero));
            Core.xUnit.Query.SerializationCheck(openBuildingPlanningMeasureResult);

            OpenBuildingPlanningMeasureResult openBuildingPlanningMeasureResult_Copy = new(openBuildingPlanningMeasureResult);
            Assert.Equal(1, openBuildingPlanningMeasureResult_Copy.CountyId);
            Assert.Equal("osm", openBuildingPlanningMeasureResult_Copy.DatasetKey);
            Assert.Equal(3, openBuildingPlanningMeasureResult_Copy.DatasetId);
            Assert.Equal(PlanningMeasureUnitType.GridCell, openBuildingPlanningMeasureResult_Copy.UnitType);
            Assert.Null(openBuildingPlanningMeasureResult_Copy.UnitId);
            Assert.Equal(1000, openBuildingPlanningMeasureResult_Copy.CellSize);
            Assert.Equal(5, openBuildingPlanningMeasureResult_Copy.CellX);
            Assert.Equal(6, openBuildingPlanningMeasureResult_Copy.CellY);
            Assert.Equal(10, openBuildingPlanningMeasureResult_Copy.MinArea);
            Assert.Equal(500, openBuildingPlanningMeasureResult_Copy.MaxSearchDistance);
            Assert.Equal(1000000, openBuildingPlanningMeasureResult_Copy.UnitArea);
            Assert.Equal(0.5, openBuildingPlanningMeasureResult_Copy.Coverage);
            Assert.Equal(4L, openBuildingPlanningMeasureResult_Copy.BuildingCount);
            Assert.Equal(400, openBuildingPlanningMeasureResult_Copy.FootprintArea);
            Assert.Equal(3L, openBuildingPlanningMeasureResult_Copy.NearestCount);
            Assert.Equal(1L, openBuildingPlanningMeasureResult_Copy.NearestBeyondCount);
            Assert.Equal(1L, openBuildingPlanningMeasureResult_Copy.NearestEdgeCount);
            Assert.Equal(2L, openBuildingPlanningMeasureResult_Copy.NearestZeroCount);
            Assert.Equal(5.5, openBuildingPlanningMeasureResult_Copy.NearestMedian);
            Assert.Equal(0, openBuildingPlanningMeasureResult_Copy.NearestP10);
            Assert.Equal(9, openBuildingPlanningMeasureResult_Copy.NearestP90);
            Assert.Equal(12, openBuildingPlanningMeasureResult_Copy.NearestNonTouchingMedian);
            Assert.Equal([2L, 0L, 1L], openBuildingPlanningMeasureResult_Copy.NearestHistogram!);
            Assert.Equal(1L, openBuildingPlanningMeasureResult_Copy.LoD2BuildingCount);
            Assert.Equal(100, openBuildingPlanningMeasureResult_Copy.LoD2FootprintArea);
            Assert.Equal(141, openBuildingPlanningMeasureResult_Copy.LoD2RoofArea);
            Assert.Equal(openBuildingPlanningMeasureResult.ComputedAt, openBuildingPlanningMeasureResult_Copy.ComputedAt);

            OpenBuildingPlanningDifferenceResult openBuildingPlanningDifferenceResult = new(openBuildingPlanningMeasureResult, openBuildingPlanningMeasureResult, 12, 0.5, 0.25, true);
            Core.xUnit.Query.SerializationCheck(openBuildingPlanningDifferenceResult);

            OpenBuildingPlanningDifferenceResult openBuildingPlanningDifferenceResult_Copy = new(openBuildingPlanningDifferenceResult);
            Assert.Equal("osm", openBuildingPlanningDifferenceResult_Copy.Dataset!.DatasetKey);
            Assert.Equal("osm", openBuildingPlanningDifferenceResult_Copy.BDOT!.DatasetKey);
            Assert.Equal(12, openBuildingPlanningDifferenceResult_Copy.AreaDifference);
            Assert.Equal(0.5, openBuildingPlanningDifferenceResult_Copy.RelativeDifference);
            Assert.Equal(0.25, openBuildingPlanningDifferenceResult_Copy.ShareDifference);
            Assert.True(openBuildingPlanningDifferenceResult_Copy.IsSignificant);
        }

        /// <summary>
        /// Builds an axis-aligned rectangle of the planning measure facts.
        /// </summary>
        /// <param name="x">The X of the lower-left corner.</param>
        /// <param name="y">The Y of the lower-left corner.</param>
        /// <param name="width">The width in metres.</param>
        /// <param name="height">The height in metres.</param>
        /// <returns>The rectangle.</returns>
        private static NetTopologySuite.Geometries.Geometry OpenBuildingPlanningMeasure_Box(double x, double y, double width, double height)
        {
            return new NetTopologySuite.Geometries.GeometryFactory().ToGeometry(new NetTopologySuite.Geometries.Envelope(x, x + width, y, y + height));
        }

        /// <summary>
        /// Builds a footprint of county part 1.
        /// </summary>
        /// <param name="key">The footprint key.</param>
        /// <param name="geometry">The footprint.</param>
        /// <returns>The item.</returns>
        private static OpenBuildingMatchItem OpenBuildingPlanningMeasure_Item(string key, NetTopologySuite.Geometries.Geometry geometry)
        {
            return new OpenBuildingMatchItem(1, key, null, null, geometry, geometry.Area, geometry.Centroid.X, geometry.Centroid.Y, false);
        }

        /// <summary>
        /// Computes the measures of a single county part, part 1.
        /// </summary>
        /// <param name="openBuildingMatchItems">The footprints.</param>
        /// <param name="geometry_County">The county part.</param>
        /// <param name="geometries_Municipality">The municipalities.</param>
        /// <param name="geometry_Scope">The covered area.</param>
        /// <param name="cellSizes">The grid cell sizes.</param>
        /// <param name="minArea">The minimum footprint area.</param>
        /// <param name="maxSearchDistance">The search cap.</param>
        /// <param name="roofAreas_LoD2">The LoD2 roof areas.</param>
        /// <param name="datasetKey">The dataset key.</param>
        /// <returns>The rows.</returns>
        private static List<OpenBuildingPlanningMeasureResult> OpenBuildingPlanningMeasure_Compute(
            IEnumerable<OpenBuildingMatchItem> openBuildingMatchItems,
            NetTopologySuite.Geometries.Geometry geometry_County,
            Dictionary<int, NetTopologySuite.Geometries.Geometry>? geometries_Municipality = null,
            NetTopologySuite.Geometries.Geometry? geometry_Scope = null,
            int[]? cellSizes = null,
            double minArea = 0,
            double maxSearchDistance = 500,
            Dictionary<(int CountyId, string Key), double>? roofAreas_LoD2 = null,
            string datasetKey = "osm")
        {
            List<OpenBuildingPlanningMeasureResult>? result = Query.OpenBuildingPlanningMeasureResults(openBuildingMatchItems, datasetKey, null, new Dictionary<int, NetTopologySuite.Geometries.Geometry>() { [1] = geometry_County }, null, geometries_Municipality, geometry_Scope, cellSizes, minArea, maxSearchDistance, roofAreas_LoD2);
            Assert.NotNull(result);

            return result;
        }

        /// <summary>
        /// Builds a county row with no footprint, for the comparison facts.
        /// </summary>
        /// <param name="countyId">The county part.</param>
        /// <param name="datasetKey">The dataset key.</param>
        /// <param name="coverage">The covered share.</param>
        /// <returns>The row.</returns>
        private static OpenBuildingPlanningMeasureResult OpenBuildingPlanningMeasure_Row(int countyId, string datasetKey, double coverage)
        {
            return new OpenBuildingPlanningMeasureResult(countyId, datasetKey, null, PlanningMeasureUnitType.County, countyId, null, null, null, 0, 500, 1000000, coverage, 0, 0, 0, 0, 0, 0, null, null, null, null, null, 0, 0, 0);
        }
    }
}
