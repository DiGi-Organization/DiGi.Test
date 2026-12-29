using DiGi.Geometry.Spatial;
using DiGi.Geometry.Spatial.Classes;

namespace DiGi.Geometry.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="Extrusion{TSurface3D}.Move"/> translates by its argument, leaves the extrusion vector alone and refuses null.
        /// <para>Before the fix the surface moved by the extrusion vector instead: the box started at (0, 0, 2) and Move(null) succeeded.</para>
        /// </summary>
        [Fact]
        public void Extrusion_Move()
        {
            Rectangle3D rectangle3D = new(Create.Plane(0), 1, 1);
            PolygonalFaceExtrusion polygonalFaceExtrusion = new(new PolygonalFace3D(rectangle3D), new Spatial.Classes.Vector3D(0, 0, 2));

            Assert.True(polygonalFaceExtrusion.Move(new Spatial.Classes.Vector3D(5, 0, 0)));

            BoundingBox3D? boundingBox3D = polygonalFaceExtrusion.GetBoundingBox();
            Assert.NotNull(boundingBox3D);
            Assert.Equal(5, boundingBox3D!.MinX, 9);
            Assert.Equal(0, boundingBox3D.MinY, 9);
            Assert.Equal(0, boundingBox3D.MinZ, 9);
            Assert.Equal(6, boundingBox3D.MaxX, 9);
            Assert.Equal(1, boundingBox3D.MaxY, 9);
            Assert.Equal(2, boundingBox3D.MaxZ, 9);

            Spatial.Classes.Vector3D? vector = polygonalFaceExtrusion.Vector;
            Assert.NotNull(vector);
            Assert.Equal(0, vector!.X, 9);
            Assert.Equal(0, vector.Y, 9);
            Assert.Equal(2, vector.Z, 9);

            Assert.False(polygonalFaceExtrusion.Move(null));

            boundingBox3D = polygonalFaceExtrusion.GetBoundingBox();
            Assert.NotNull(boundingBox3D);
            Assert.Equal(5, boundingBox3D!.MinX, 9);
            Assert.Equal(6, boundingBox3D.MaxX, 9);
        }
    }
}
