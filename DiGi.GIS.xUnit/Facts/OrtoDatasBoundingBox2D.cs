using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.Classes;
using System;

namespace DiGi.GIS.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the area of a building's orthophotos is its extents with the offset on every side, square around the same centre when asked, and nothing without a geometry.
        /// </summary>
        [Fact]
        public void OrtoDatasBoundingBox2D()
        {
            PolygonalFace2D? polygonalFace2D = Geometry.Planar.Create.PolygonalFace2D(new Polygon2D([new Point2D(100, 200), new Point2D(120, 200), new Point2D(120, 210), new Point2D(100, 210)]), null);
            Building2D building2D = new(Guid.NewGuid(), "B", polygonalFace2D, 1, null, null, []);

            BoundingBox2D? boundingBox2D = building2D.OrtoDatasBoundingBox2D();
            Assert.Equal((95, 195, 125, 215), (boundingBox2D!.Min!.X, boundingBox2D.Min.Y, boundingBox2D.Max!.X, boundingBox2D.Max.Y));

            BoundingBox2D? boundingBox2D_Squared = building2D.OrtoDatasBoundingBox2D(1, true);
            Assert.Equal((99, 194, 121, 216), (boundingBox2D_Squared!.Min!.X, boundingBox2D_Squared.Min.Y, boundingBox2D_Squared.Max!.X, boundingBox2D_Squared.Max.Y));

            Assert.Null(new Building2D(Guid.NewGuid(), "B", null, 1, null, null, []).OrtoDatasBoundingBox2D());
            Assert.Null(Query.OrtoDatasBoundingBox2D(null));
        }
    }
}
