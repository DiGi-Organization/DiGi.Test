using DiGi.Geometry.Spatial;
using DiGi.Geometry.Spatial.Classes;

namespace DiGi.Geometry.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Extrusion{TSurface3D}.GetBoundingBox"/> on a 2 × 2 face extruded by an oblique vector.
        /// <para>The box spans the surface and the surface moved by the vector: before the fix it added the surface's own corners again and reported Max.Z = 0.</para>
        /// </summary>
        [Fact]
        public void Extrusion_GetBoundingBox()
        {
            Rectangle3D rectangle3D = new(Create.Plane(0), 2, 2);
            BoundingBox3D? boundingBox3D_Surface = rectangle3D.GetBoundingBox();
            Assert.NotNull(boundingBox3D_Surface);

            PolygonalFaceExtrusion polygonalFaceExtrusion = new(new PolygonalFace3D(rectangle3D), new Spatial.Classes.Vector3D(1, -3, 2));

            BoundingBox3D? boundingBox3D = polygonalFaceExtrusion.GetBoundingBox();
            Assert.NotNull(boundingBox3D);

            Assert.Equal(boundingBox3D_Surface!.MinX, boundingBox3D!.MinX, 9);
            Assert.Equal(boundingBox3D_Surface.MaxX + 1, boundingBox3D.MaxX, 9);
            Assert.Equal(boundingBox3D_Surface.MinY - 3, boundingBox3D.MinY, 9);
            Assert.Equal(boundingBox3D_Surface.MaxY, boundingBox3D.MaxY, 9);
            Assert.Equal(0, boundingBox3D.MinZ, 9);
            Assert.Equal(2, boundingBox3D.MaxZ, 9);

            Polyhedron? polyhedron = Create.Polyhedron(polygonalFaceExtrusion);
            Assert.NotNull(polyhedron);

            BoundingBox3D? boundingBox3D_Polyhedron = polyhedron!.GetBoundingBox();
            Assert.NotNull(boundingBox3D_Polyhedron);
            Assert.Equal(boundingBox3D_Polyhedron!.GetVolume(), boundingBox3D.GetVolume(), 9);
        }
    }
}
