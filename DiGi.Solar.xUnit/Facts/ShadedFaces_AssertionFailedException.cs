using DiGi.Geometry.Planar.Classes;
using System.Reflection;

namespace DiGi.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="Query.ShadedFaces(PolygonalFace2D?, IEnumerable{PolygonalFace2D}?)"/> returns the shaded area, rather than throwing, for shadows whose union NetTopologySuite answers with an <c>AssertionFailedException</c> (DiGi-Organization/DiGi.Solar#18).
        /// <para>Each fixture is a JSON list recorded from a failing production solve: the first entry is the receiver, every following entry is one of its shadow faces, already in the receiver's plane coordinates. The shadow count differs per fixture, so the shadows are taken as everything after the first face instead of a fixed number.</para>
        /// <para>The shaded area is asserted twice: it never exceeds the receiver's own area - a shadow cannot shade more than the face it falls on - and it matches the recorded value, 44.097863 m² within 1e-2 for <c>ShadedFaces_AssertionFailedException_78249.json</c> and 0.091721 m² within 1e-3 for <c>ShadedFaces_AssertionFailedException_55417.json</c>.</para>
        /// </summary>
        [Fact]
        public void ShadedFaces_AssertionFailedException()
        {
            (string FileName, double Area, double Tolerance)[] tuples =
            [
                ("ShadedFaces_AssertionFailedException_78249.json", 44.097863, 1e-2),
                ("ShadedFaces_AssertionFailedException_55417.json", 0.091721, 1e-3)
            ];

            foreach ((string fileName, double area_Expected, double tolerance) in tuples)
            {
                string? path = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), fileName);
                Assert.False(string.IsNullOrWhiteSpace(path));

                List<PolygonalFace2D>? polygonalFace2Ds = Core.Convert.ToDiGi<PolygonalFace2D>((Core.Classes.Path)path);
                Assert.NotNull(polygonalFace2Ds);
                Assert.NotEmpty(polygonalFace2Ds);

                PolygonalFace2D polygonalFace2D_Receiver = polygonalFace2Ds[0];
                double area_Receiver = polygonalFace2D_Receiver.GetArea();

                List<PolygonalFace2D> polygonalFace2Ds_Shadow = polygonalFace2Ds.GetRange(1, polygonalFace2Ds.Count - 1);

                List<PolygonalFace2D>? polygonalFace2Ds_Shaded = Query.ShadedFaces(polygonalFace2D_Receiver, polygonalFace2Ds_Shadow);
                Assert.NotNull(polygonalFace2Ds_Shaded);

                double area_Shaded = polygonalFace2Ds_Shaded.Sum(x => x.GetArea());
                Assert.True(area_Shaded <= area_Receiver + 1e-6, $"{fileName}: shaded {area_Shaded} above receiver {area_Receiver}");
                Assert.True(Math.Abs(area_Shaded - area_Expected) <= tolerance, $"{fileName}: shaded {area_Shaded} differs from expected {area_Expected} by more than {tolerance}");
            }
        }
    }
}