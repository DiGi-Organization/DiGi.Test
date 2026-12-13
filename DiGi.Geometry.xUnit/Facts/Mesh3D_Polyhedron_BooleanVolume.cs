using DiGi.Geometry.Spatial;
using DiGi.Geometry.Spatial.Classes;
using DiGi.Geometry.Spatial.Interfaces;
using System.Collections.Generic;

namespace DiGi.Geometry.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Create.Mesh3D(Polyhedron?, double)"/> and <see cref="Mesh3D.GetVolume"/> on the boolean results of two 2 × 2 × 2 boxes offset by 1 in X.
        /// <para>Every triangle of a triangulated face winds counter-clockwise about the face normal, and the mesh of a closed polyhedron is wound outward whatever side its face normals point to, so the divergence volume is 12 for the union and 4 for the intersection and the difference. Before the fix the triangles kept the arbitrary winding of the 2D triangulator and the volumes were 4 and 1.333; the plain box reported 8 only because its misoriented faces pass through the origin.</para>
        /// </summary>
        [Fact]
        public void Mesh3D_Polyhedron_BooleanVolume()
        {
            Polyhedron polyhedron_1 = Mesh3D_Polyhedron_BooleanVolume_Box(0);
            Polyhedron polyhedron_2 = Mesh3D_Polyhedron_BooleanVolume_Box(1);

            Assert.Equal(8, Mesh3D_Polyhedron_BooleanVolume_Volume(polyhedron_1), 6);

            List<Polyhedron>? polyhedrons_Union = Query.Union(polyhedron_1, polyhedron_2);
            Assert.NotNull(polyhedrons_Union);
            Assert.Single(polyhedrons_Union!);
            Assert.Equal(12, Mesh3D_Polyhedron_BooleanVolume_Volume(polyhedrons_Union![0]), 4);

            List<Polyhedron>? polyhedrons_Intersection = Query.Intersection(polyhedron_1, polyhedron_2);
            Assert.NotNull(polyhedrons_Intersection);
            Assert.Single(polyhedrons_Intersection!);
            Assert.Equal(4, Mesh3D_Polyhedron_BooleanVolume_Volume(polyhedrons_Intersection![0]), 4);

            List<Polyhedron>? polyhedrons_Difference = Query.Difference(polyhedron_1, polyhedron_2);
            Assert.NotNull(polyhedrons_Difference);
            Assert.Single(polyhedrons_Difference!);
            Assert.Equal(4, Mesh3D_Polyhedron_BooleanVolume_Volume(polyhedrons_Difference![0]), 4);
        }

        /// <summary>
        /// Tests <see cref="Create.Mesh3D(Polyhedron?, double)"/> on an asymmetric solid away from the origin: an L-shaped face (area 5) extruded by 3.
        /// <para>The volume is 15 with the face normals as created and still 15 with every face turned inward by <see cref="IPolyhedron.SetNormal(int, Core.Enums.Side, double)"/>, so the mesh orientation does not depend on the side the face normals point to.</para>
        /// </summary>
        [Fact]
        public void Mesh3D_Polyhedron_Orientation()
        {
            Polygon3D polygon3D = new(Create.Plane(new Point3D(5, 7, 11)), [new(0, 0), new(3, 0), new(3, 1), new(1, 1), new(1, 3), new(0, 3)]);

            Polyhedron? polyhedron = Create.Polyhedron(new PolygonalFaceExtrusion(new PolygonalFace3D(polygon3D), new Spatial.Classes.Vector3D(0, 0, 3)));
            Assert.NotNull(polyhedron);

            Assert.Equal(15, Mesh3D_Polyhedron_BooleanVolume_Volume(polyhedron!), 6);

            for (int i = 0; i < polyhedron!.Count; i++)
            {
                polyhedron.SetNormal(i, Core.Enums.Side.Internal);
            }

            Assert.Equal(15, Mesh3D_Polyhedron_BooleanVolume_Volume(polyhedron), 6);
        }

        /// <summary>
        /// Creates a 2 × 2 × 2 box as an extruded <see cref="Rectangle3D"/> on the ground plane, moved by <paramref name="x"/> along X.
        /// </summary>
        /// <param name="x">The offset along X.</param>
        /// <returns>The box polyhedron.</returns>
        private static Polyhedron Mesh3D_Polyhedron_BooleanVolume_Box(double x)
        {
            Rectangle3D rectangle3D = new(Create.Plane(new Point3D(x, 0, 0)), 2, 2);

            Polyhedron? result = Create.Polyhedron(new PolygonalFaceExtrusion(new PolygonalFace3D(rectangle3D), new Spatial.Classes.Vector3D(0, 0, 2)));
            Assert.NotNull(result);
            return result!;
        }

        /// <summary>
        /// Gets the mesh volume of a polyhedron after asserting that every triangle of every face winds about the face's plane normal.
        /// </summary>
        /// <param name="polyhedron">The polyhedron.</param>
        /// <returns>The volume of <see cref="Create.Mesh3D(Polyhedron?, double)"/>.</returns>
        private static double Mesh3D_Polyhedron_BooleanVolume_Volume(Polyhedron polyhedron)
        {
            foreach (IPolygonalFace3D polygonalFace3D in polyhedron.PolygonalFaces!)
            {
                Spatial.Classes.Vector3D? normal = polygonalFace3D.Plane?.Normal;
                Assert.NotNull(normal);

                List<Triangle3D>? triangle3Ds = polygonalFace3D.Triangulate();
                Assert.NotNull(triangle3Ds);
                Assert.NotEmpty(triangle3Ds!);

                foreach (Triangle3D triangle3D in triangle3Ds!)
                {
                    List<Point3D> point3Ds = triangle3D.GetPoints()!;
                    Spatial.Classes.Vector3D? vector3D = new Spatial.Classes.Vector3D(point3Ds[0], point3Ds[1]).CrossProduct(new Spatial.Classes.Vector3D(point3Ds[0], point3Ds[2]));
                    Assert.True(vector3D!.DotProduct(normal) > 0);
                }
            }

            Mesh3D? mesh3D = Create.Mesh3D(polyhedron);
            Assert.NotNull(mesh3D);
            return mesh3D!.GetVolume();
        }
    }
}
