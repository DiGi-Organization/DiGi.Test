using DiGi.Geometry.Planar;
using DiGi.Geometry.Planar.Classes;
using NetTopologySuite.Geometries;
using System.Reflection;

namespace DiGi.Geometry.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <see cref="Query.Union(IEnumerable{Planar.Interfaces.IPolygonalFace2D}?, double)"/> unions faces on which <c>OverlayNGRobust</c> throws an <c>AssertionFailedException</c> ("found two shells in EdgeRing list"), which is not a <c>TopologyException</c> (DiGi-Organization/DiGi.Solar#18).
        /// <para>Each fixture is a receiver face followed by its shadow faces, recorded from the production solar solve failures of 2026-12-18 and 2026-12-19 (county ids 55417 and 78249). The fact drops the receiver, first proves the shadows still trigger the assertion, then that the union is made of valid faces with the recorded count and total area.</para>
        /// </summary>
        [Fact]
        public void Union_AssertionFailedException()
        {
            (string FileName, int Count, double Area)[] tuples =
            [
                ("ShadedFaces_AssertionFailedException_78249.json", 1, 1584.848618),
                ("ShadedFaces_AssertionFailedException_55417.json", 2, 92.287563),
            ];

            foreach ((string fileName, int count_Expected, double area_Expected) in tuples)
            {
                string? path = DiGi.Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), fileName);
                Assert.False(string.IsNullOrWhiteSpace(path));

                List<PolygonalFace2D>? polygonalFace2Ds = DiGi.Core.Convert.ToDiGi<PolygonalFace2D>((DiGi.Core.Classes.Path)path);
                Assert.NotNull(polygonalFace2Ds);

                // The first face is the receiver; the rest are the shadows.
                List<PolygonalFace2D> polygonalFace2Ds_Shadow = polygonalFace2Ds.GetRange(1, polygonalFace2Ds.Count - 1);
                Assert.NotEmpty(polygonalFace2Ds_Shadow);

                List<Polygon> polygons = [];
                foreach (PolygonalFace2D polygonalFace2D_Shadow in polygonalFace2Ds_Shadow)
                {
                    Polygon? polygon = polygonalFace2D_Shadow.ToNTS();
                    Assert.NotNull(polygon);
                    Assert.True(polygon.IsValid);
                    polygons.Add(polygon);
                }

                Assert.Throws<NetTopologySuite.Utilities.AssertionFailedException>(() => NetTopologySuite.Operation.OverlayNG.OverlayNGRobust.Union(polygons));

                List<PolygonalFace2D>? polygonalFace2Ds_Union = polygonalFace2Ds_Shadow.Union();
                Assert.NotNull(polygonalFace2Ds_Union);
                Assert.Equal(count_Expected, polygonalFace2Ds_Union.Count);

                foreach (PolygonalFace2D polygonalFace2D_Union in polygonalFace2Ds_Union)
                {
                    Polygon? polygon = polygonalFace2D_Union.ToNTS();
                    Assert.NotNull(polygon);
                    Assert.True(polygon.IsValid);
                }

                Assert.Equal(area_Expected, polygonalFace2Ds_Union.Sum(x => x.GetArea()), 1e-3);
            }
        }
    }
}
