using DiGi.Geometry.Planar.Classes;
using System.Reflection;

namespace DiGi.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="Query.ShadedFaces(PolygonalFace2D?, IEnumerable{PolygonalFace2D}?)"/> loses no part of a shadow, and that the last digits of the coordinates do not decide the shaded area (DiGi-Organization/DiGi.Node#15).
        /// <para>Each fixture is a JSON list recorded from a solve: the first entry is the receiver, every following entry is one of its shadow faces. Merged in floating point, NetTopologySuite reported success and left a piece out: of the wall with the sun in front (<c>Front</c>) 26 % read as shaded instead of 63 %, and of the wall with the sun behind it (<c>Behind</c>) 83 % instead of all of it. On <c>Clip</c> the merge was right and the clip to the receiver lost 2 %.</para>
        /// <para>The <c>_Rounding</c> fixtures hold the same shadows, recorded with other rounding of the sine and cosine of the sun. They did not lose anything, so two honest computers disagreed.</para>
        /// <para>The expected shares were confirmed by looking up some 2 000 points of each receiver in its unmerged shadows.</para>
        /// </summary>
        [Fact]
        public void ShadedFaces_LostShadow()
        {
            (string Name, double Share)[] tuples =
            [
                ("Front", 0.628470),
                ("Behind", 0.999500),
                ("Clip", 0.999956)
            ];

            foreach ((string name, double share_Expected) in tuples)
            {
                double share = Share($"ShadedFaces_LostShadow_{name}.json");
                double share_Rounding = Share($"ShadedFaces_LostShadow_{name}_Rounding.json");

                Assert.True(Math.Abs(share - share_Expected) <= 1e-5, $"{name}: {share} shaded instead of {share_Expected}");
                Assert.True(Math.Abs(share - share_Rounding) <= 1e-6, $"{name}: {share} shaded, and {share_Rounding} with other rounding");
            }

            static double Share(string fileName)
            {
                string? path = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), fileName);
                Assert.False(string.IsNullOrWhiteSpace(path));

                List<PolygonalFace2D>? polygonalFace2Ds = Core.Convert.ToDiGi<PolygonalFace2D>((Core.Classes.Path)path);
                Assert.NotNull(polygonalFace2Ds);
                Assert.True(polygonalFace2Ds.Count > 1);

                List<PolygonalFace2D>? polygonalFace2Ds_Shaded = polygonalFace2Ds[0].ShadedFaces(polygonalFace2Ds.GetRange(1, polygonalFace2Ds.Count - 1));
                Assert.NotNull(polygonalFace2Ds_Shaded);

                return polygonalFace2Ds_Shaded.Sum(x => x.GetArea()) / polygonalFace2Ds[0].GetArea();
            }
        }
    }
}
