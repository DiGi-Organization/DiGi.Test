using DiGi.Analytical.Building.Classes;
using DiGi.Analytical.Building.Enums;
using DiGi.Analytical.Building.Interfaces;
using DiGi.Analytical.Classes;
using DiGi.Core.Interfaces;
using DiGi.Geometry.Core.Enums;
using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Spatial;
using DiGi.Geometry.Spatial.Classes;

namespace DiGi.GLTF.Analytical.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <c>DiGi.GLTF.Analytical.Convert.ToGLTF_GLTFNodes</c> (<c>Component</c> detail level) exports the openings hosted on a component: a wall hosting a window and a door yields exactly three nodes, the window node carries opacity 0.5, the door and the wall carry opacity 1, and each opening node's reference extends the wall node's reference.
        /// <para>On the unmodified converter the openings are never exported (an <c>IOpening</c> is not an <c>IComponent</c>), so this fact fails with one node instead of three.</para>
        /// </summary>
        [Fact]
        public void ToGLTF_GLTFNodes_BuildingModel_Openings()
        {
            SurfaceWall surfaceWall = ToGLTF_GLTFNodes_Fixture_SurfaceWall();

            Window window = new(ToGLTF_GLTFNodes_Fixture_Plane(2, 0, 0.5));
            WindowConstruction windowConstruction = ToGLTF_GLTFNodes_Fixture_WindowConstruction(1.2, 1.5);

            Door door = new(ToGLTF_GLTFNodes_Fixture_Plane(5, 0, 0));
            DoorConstruction doorConstruction = new("Door Construction", ToGLTF_GLTFNodes_Fixture_Rectangle(0, 0, 1, 2.1));

            BuildingModel buildingModel = new();
            Assert.True(buildingModel.Assign(surfaceWall, window, windowConstruction));
            Assert.True(buildingModel.Assign(surfaceWall, door, doorConstruction));

            IReference? reference = Core.Create.UniqueReference(buildingModel);

            List<DiGi.GLTF.Classes.GLTFNode>? gLTFNodes = DiGi.GLTF.Analytical.Convert.ToGLTF_GLTFNodes(buildingModel, reference, Core.Constants.Tolerance.Distance, BuildingModelDetailLevel.Component);
            Assert.NotNull(gLTFNodes);
            Assert.Equal(3, gLTFNodes!.Count);

            DiGi.GLTF.Classes.GLTFNode? gLTFNode_Wall = gLTFNodes.Find(x => x.Reference is not null && x.Reference.Contains(surfaceWall.Guid.ToString("N")));
            DiGi.GLTF.Classes.GLTFNode? gLTFNode_Window = gLTFNodes.Find(x => x.Reference is not null && x.Reference.Contains(window.Guid.ToString("N")));
            DiGi.GLTF.Classes.GLTFNode? gLTFNode_Door = gLTFNodes.Find(x => x.Reference is not null && x.Reference.Contains(door.Guid.ToString("N")));
            Assert.NotNull(gLTFNode_Wall);
            Assert.NotNull(gLTFNode_Window);
            Assert.NotNull(gLTFNode_Door);

            Assert.Equal(1, gLTFNode_Wall!.Opacity);
            Assert.Equal(0.5, gLTFNode_Window!.Opacity);
            Assert.Equal(1, gLTFNode_Door!.Opacity);

            // Each opening node's reference extends the wall node's reference.
            Assert.Contains(gLTFNode_Wall.Reference!, gLTFNode_Window.Reference!);
            Assert.Contains(gLTFNode_Wall.Reference!, gLTFNode_Door.Reference!);
        }

        /// <summary>
        /// Tests that <c>DiGi.GLTF.Analytical.Convert.ToGLTF_GLTFNodes</c> (<c>Component</c> detail level) skips an opening that has no construction without throwing: a wall hosting a construction-less window yields exactly one node (the wall).
        /// </summary>
        [Fact]
        public void ToGLTF_GLTFNodes_OpeningWithoutConstruction_Skipped()
        {
            SurfaceWall surfaceWall = ToGLTF_GLTFNodes_Fixture_SurfaceWall();
            Window window = new(ToGLTF_GLTFNodes_Fixture_Plane(2, 0, 0.5));

            BuildingModel buildingModel = new();
            Assert.True(buildingModel.Assign(surfaceWall, window));

            IReference? reference = Core.Create.UniqueReference(buildingModel);

            List<DiGi.GLTF.Classes.GLTFNode>? gLTFNodes = DiGi.GLTF.Analytical.Convert.ToGLTF_GLTFNodes(buildingModel, reference, Core.Constants.Tolerance.Distance, BuildingModelDetailLevel.Component);
            Assert.NotNull(gLTFNodes);
            Assert.Single(gLTFNodes!);
            Assert.Equal(1, gLTFNodes[0].Opacity);
            Assert.NotNull(gLTFNodes[0].Reference);
            Assert.Contains(surfaceWall.Guid.ToString("N"), gLTFNodes[0].Reference!);
        }

        /// <summary>
        /// Creates the vertical XZ plane used by the fixtures - axis X along world X, axis Y along world Z.
        /// </summary>
        /// <param name="x">The X coordinate of the plane origin.</param>
        /// <param name="y">The Y coordinate of the plane origin (the out-of-plane offset).</param>
        /// <param name="z">The Z coordinate of the plane origin.</param>
        /// <returns>The created <see cref="Plane"/>.</returns>
        private static Plane ToGLTF_GLTFNodes_Fixture_Plane(double x, double y, double z)
        {
            return new Plane(new Point3D(x, y, z), new Vector3D(1, 0, 0), new Vector3D(0, 0, 1));
        }

        /// <summary>
        /// Creates an axis-aligned rectangular <see cref="PolygonalFace2D"/>.
        /// </summary>
        /// <param name="minX">The minimum X coordinate.</param>
        /// <param name="minY">The minimum Y coordinate.</param>
        /// <param name="maxX">The maximum X coordinate.</param>
        /// <param name="maxY">The maximum Y coordinate.</param>
        /// <returns>The created <see cref="PolygonalFace2D"/>.</returns>
        private static PolygonalFace2D ToGLTF_GLTFNodes_Fixture_Rectangle(double minX, double minY, double maxX, double maxY)
        {
            Polygon2D polygon2D = new([new Point2D(minX, minY), new Point2D(maxX, minY), new Point2D(maxX, maxY), new Point2D(minX, maxY)]);
            PolygonalFace2D? polygonalFace2D = DiGi.Geometry.Planar.Create.PolygonalFace2D(polygon2D, null);
            Assert.NotNull(polygonalFace2D);

            return polygonalFace2D;
        }

        /// <summary>
        /// Creates a 10 x 3 <see cref="SurfaceWall"/> on the vertical XZ plane through the world origin.
        /// </summary>
        /// <returns>The created <see cref="SurfaceWall"/>.</returns>
        private static SurfaceWall ToGLTF_GLTFNodes_Fixture_SurfaceWall()
        {
            PolygonalFace3D? polygonalFace3D = ToGLTF_GLTFNodes_Fixture_Plane(0, 0, 0).Convert(ToGLTF_GLTFNodes_Fixture_Rectangle(0, 0, 10, 3));
            Assert.NotNull(polygonalFace3D);

            SurfaceWall? surfaceWall = DiGi.Analytical.Building.Create.SurfaceWall(polygonalFace3D);
            Assert.NotNull(surfaceWall);

            return surfaceWall;
        }

        /// <summary>
        /// Creates a <see cref="WindowConstruction"/> with a rectangular outline anchored at the plane origin.
        /// </summary>
        /// <param name="width">The width of the outline.</param>
        /// <param name="height">The height of the outline.</param>
        /// <returns>The created <see cref="WindowConstruction"/>.</returns>
        private static WindowConstruction ToGLTF_GLTFNodes_Fixture_WindowConstruction(double width, double height)
        {
            return new WindowConstruction("Window Construction", ToGLTF_GLTFNodes_Fixture_Rectangle(0, 0, width, height));
        }

        /// <summary>
        /// Tests that the envelope export of <c>DiGi.GLTF.Analytical.Convert.ToGLTF_GLTFNodes</c> (<c>Envelope</c> detail level) winds every triangle of the external shell counter-clockwise about the outward normal of the shell face that holds it, without the converter's hand-written re-winding loop.
        /// <para>The box is closed by six components around one space and exported twice: wound outward as stored, and with the wall at index 2 stored inward so <c>GetExternalShell</c> has to turn it. Every exported triangle is matched to the shell face whose plane holds its centroid, the shell's own plane normals are checked outward against the box centre so an inward shell cannot let the guard pass, and the exported triangle sequence is compared point for point with the shell's direct triangulation - the comparison that shows the removed re-winding loop changed nothing. The fact passes with and without that loop; without the DiGi.Geometry winding fix (0.8.9) it fails.</para>
        /// </summary>
        [Fact]
        public void ToGLTF_GLTFNodes_Envelope_TriangleWinding()
        {
            double tolerance = Core.Constants.Tolerance.Distance;

            int[][] indexes_Reversed_Variants = [[], [2]];
            foreach (int[] indexes_Reversed in indexes_Reversed_Variants)
            {
                List<(IComponent Component, Vector3D Normal)> components = ToGLTF_GLTFNodes_Fixture_Box(0, 0, 0, 10, 8, 3, indexes_Reversed);

                // The centre of the 0,0,0 to 10,8,3 box.
                Space space = new(new Point3D(5, 4, 1.5), "Space");

                BuildingModel buildingModel = new();
                foreach ((IComponent component, Vector3D _) in components)
                {
                    Assert.True(buildingModel.Assign(component, space));
                }

                IReference? reference = Core.Create.UniqueReference(buildingModel);

                List<DiGi.GLTF.Classes.GLTFNode>? gLTFNodes = DiGi.GLTF.Analytical.Convert.ToGLTF_GLTFNodes(buildingModel, reference, tolerance, BuildingModelDetailLevel.Envelope);
                Assert.NotNull(gLTFNodes);
                Assert.Single(gLTFNodes!);

                Mesh3D? mesh3D = gLTFNodes![0].Mesh3D;
                Assert.NotNull(mesh3D);

                List<Triangle3D>? triangle3Ds_Exported = mesh3D!.GetTriangles();
                Assert.NotNull(triangle3Ds_Exported);
                Assert.NotEmpty(triangle3Ds_Exported!);

                // The same shell call the converter makes: outward plane normals with rings following them.
                Shell? shell = buildingModel.GetExternalShell(Side.External, Orientation.CounterClockwise, Orientation.Clockwise, tolerance);
                Assert.NotNull(shell);

                List<Face>? faces = shell!.PolygonalFaces;
                Assert.NotNull(faces);
                Assert.Equal(6, faces!.Count);

                List<Triangle3D> triangle3Ds_Expected = [];
                foreach (Face face in faces)
                {
                    Vector3D? vector3D_Face = face.Plane?.Normal?.Unit;
                    Assert.NotNull(vector3D_Face);

                    Point3D? point3D_Origin = face.Plane?.Origin;
                    Assert.NotNull(point3D_Origin);

                    // Outwardness is checked against the box centre, so a shell handing back inward normals cannot let the winding guard below pass.
                    Vector3D vector3D_Offset = new(point3D_Origin!.X - 5, point3D_Origin!.Y - 4, point3D_Origin!.Z - 1.5);
                    Assert.True(vector3D_Face! * vector3D_Offset > 0, "The shell face normal points into the box, so the winding guard below proves nothing.");

                    List<Triangle3D>? triangle3Ds_Face = face.Triangulate(tolerance);
                    Assert.NotNull(triangle3Ds_Face);
                    Assert.NotEmpty(triangle3Ds_Face!);

                    triangle3Ds_Expected.AddRange(triangle3Ds_Face!);
                }

                Assert.Equal(12, triangle3Ds_Expected.Count);
                Assert.Equal(triangle3Ds_Expected.Count, triangle3Ds_Exported!.Count);

                // The exported sequence is the shell's direct triangulation, point for point: the re-winding loop of the converter changes nothing.
                for (int i = 0; i < triangle3Ds_Expected.Count; i++)
                {
                    ToGLTF_GLTFNodes_Fixture_AssertSameTriangle(triangle3Ds_Expected[i], triangle3Ds_Exported[i]);
                }

                // Every exported triangle is wound about the outward normal of the face whose plane holds it.
                foreach (Triangle3D triangle3D in triangle3Ds_Exported)
                {
                    Vector3D? vector3D_Triangle = ToGLTF_GLTFNodes_Fixture_TriangleNormal(triangle3D);
                    Assert.NotNull(vector3D_Triangle);

                    List<Point3D>? point3Ds = triangle3D.GetPoints();
                    Assert.NotNull(point3Ds);
                    Assert.Equal(3, point3Ds!.Count);

                    Point3D point3D_Centroid = new(
                        (point3Ds[0].X + point3Ds[1].X + point3Ds[2].X) / 3,
                        (point3Ds[0].Y + point3Ds[1].Y + point3Ds[2].Y) / 3,
                        (point3Ds[0].Z + point3Ds[1].Z + point3Ds[2].Z) / 3);

                    Face? face_Matched = null;
                    foreach (Face face in faces)
                    {
                        double double_Distance = face.Plane?.Distance(point3D_Centroid) ?? double.NaN;
                        Assert.False(double.IsNaN(double_Distance), "A shell face has no plane.");

                        if (double_Distance <= tolerance)
                        {
                            Assert.True(face_Matched is null, "The exported triangle lies on more than one shell face.");
                            face_Matched = face;
                        }
                    }

                    Assert.True(face_Matched is not null, "The exported triangle lies on no face of the external shell.");

                    Vector3D? vector3D_Shell = face_Matched!.Plane?.Normal?.Unit;
                    Assert.NotNull(vector3D_Shell);
                    Assert.True(vector3D_Triangle! * vector3D_Shell! > 0, "The exported triangle is wound against its face's outward normal.");
                }
            }
        }

        /// <summary>
        /// Asserts that two triangles carry the same three points in the same order, coordinate for coordinate.
        /// </summary>
        /// <param name="triangle3D_Expected">The expected triangle. This value can be null.</param>
        /// <param name="triangle3D_Exported">The exported triangle. This value can be null.</param>
        private static void ToGLTF_GLTFNodes_Fixture_AssertSameTriangle(Triangle3D? triangle3D_Expected, Triangle3D? triangle3D_Exported)
        {
            List<Point3D>? point3Ds_Expected = triangle3D_Expected?.GetPoints();
            List<Point3D>? point3Ds_Exported = triangle3D_Exported?.GetPoints();
            Assert.NotNull(point3Ds_Expected);
            Assert.NotNull(point3Ds_Exported);
            Assert.Equal(3, point3Ds_Expected!.Count);
            Assert.Equal(3, point3Ds_Exported!.Count);

            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(point3Ds_Expected[i].X, point3Ds_Exported[i].X);
                Assert.Equal(point3Ds_Expected[i].Y, point3Ds_Exported[i].Y);
                Assert.Equal(point3Ds_Expected[i].Z, point3Ds_Exported[i].Z);
            }
        }

        /// <summary>
        /// Computes the normal of a triangle from the cross product of its edges, the way the envelope export checks winding; the points are taken in their stored order, so a reversed triangle answers the opposite vector.
        /// </summary>
        /// <param name="triangle3D">The triangle to compute the normal for. This value can be null.</param>
        /// <returns>The normal vector, or null if the triangle does not carry three points.</returns>
        private static Vector3D? ToGLTF_GLTFNodes_Fixture_TriangleNormal(Triangle3D? triangle3D)
        {
            List<Point3D>? point3Ds = triangle3D?.GetPoints();
            if (point3Ds is null || point3Ds.Count != 3)
            {
                return null;
            }

            Point3D point3D_1 = point3Ds[0];
            Point3D point3D_2 = point3Ds[1];
            Point3D point3D_3 = point3Ds[2];

            double double_X = ((point3D_2.Y - point3D_1.Y) * (point3D_3.Z - point3D_1.Z)) - ((point3D_2.Z - point3D_1.Z) * (point3D_3.Y - point3D_1.Y));
            double double_Y = ((point3D_2.Z - point3D_1.Z) * (point3D_3.X - point3D_1.X)) - ((point3D_2.X - point3D_1.X) * (point3D_3.Z - point3D_1.Z));
            double double_Z = ((point3D_2.X - point3D_1.X) * (point3D_3.Y - point3D_1.Y)) - ((point3D_2.Y - point3D_1.Y) * (point3D_3.X - point3D_1.X));

            return new Vector3D(double_X, double_Y, double_Z);
        }

        /// <summary>
        /// Builds the six components of an axis-aligned box wound outward, each paired with the outward normal of its ring; the walls at the given indexes are wound the other way so their stored face points inward.
        /// <para>Order: floor, roof, then the walls at the minimum Y, maximum X, maximum Y and minimum X.</para>
        /// </summary>
        /// <param name="xMin">The minimum X coordinate of the box.</param>
        /// <param name="yMin">The minimum Y coordinate of the box.</param>
        /// <param name="zMin">The minimum Z coordinate of the box.</param>
        /// <param name="xMax">The maximum X coordinate of the box.</param>
        /// <param name="yMax">The maximum Y coordinate of the box.</param>
        /// <param name="zMax">The maximum Z coordinate of the box.</param>
        /// <param name="indexes_Reversed">Indexes of the rings wound the other way, so their stored normal points inward.</param>
        /// <returns>The components, each with the outward normal its ring was built from.</returns>
        private static List<(IComponent Component, Vector3D Normal)> ToGLTF_GLTFNodes_Fixture_Box(double xMin, double yMin, double zMin, double xMax, double yMax, double zMax, int[] indexes_Reversed)
        {
            List<(List<Point3D> Point3Ds, Vector3D Normal)> rings =
            [
                ([new Point3D(xMin, yMin, zMin), new Point3D(xMin, yMax, zMin), new Point3D(xMax, yMax, zMin), new Point3D(xMax, yMin, zMin)], new Vector3D(0, 0, -1)),
                ([new Point3D(xMin, yMin, zMax), new Point3D(xMax, yMin, zMax), new Point3D(xMax, yMax, zMax), new Point3D(xMin, yMax, zMax)], new Vector3D(0, 0, 1)),
                ([new Point3D(xMin, yMin, zMin), new Point3D(xMax, yMin, zMin), new Point3D(xMax, yMin, zMax), new Point3D(xMin, yMin, zMax)], new Vector3D(0, -1, 0)),
                ([new Point3D(xMax, yMin, zMin), new Point3D(xMax, yMax, zMin), new Point3D(xMax, yMax, zMax), new Point3D(xMax, yMin, zMax)], new Vector3D(1, 0, 0)),
                ([new Point3D(xMax, yMax, zMin), new Point3D(xMin, yMax, zMin), new Point3D(xMin, yMax, zMax), new Point3D(xMax, yMax, zMax)], new Vector3D(0, 1, 0)),
                ([new Point3D(xMin, yMax, zMin), new Point3D(xMin, yMin, zMin), new Point3D(xMin, yMin, zMax), new Point3D(xMin, yMax, zMax)], new Vector3D(-1, 0, 0))
            ];

            List<(IComponent Component, Vector3D Normal)> result = [];
            for (int i = 0; i < rings.Count; i++)
            {
                List<Point3D> point3Ds = rings[i].Point3Ds;
                if (indexes_Reversed.Contains(i))
                {
                    point3Ds.Reverse();
                }

                Polygon3D? polygon3D = DiGi.Geometry.Spatial.Create.Polygon3D(point3Ds);
                Assert.NotNull(polygon3D);

                PolygonalFace3D? polygonalFace3D = DiGi.Geometry.Spatial.Create.PolygonalFace3D(polygon3D);
                Assert.NotNull(polygonalFace3D);

                // The stored plane follows the ring winding, so a reversed ring must read inward - otherwise that variant proves nothing.
                Vector3D? vector3D_Stored = polygonalFace3D!.Plane?.Normal;
                Assert.NotNull(vector3D_Stored);
                Assert.True(indexes_Reversed.Contains(i) ? vector3D_Stored! * rings[i].Normal < 0 : vector3D_Stored! * rings[i].Normal > 0, "The fixture face was not stored the way its ring was wound, so the fact proves nothing.");

                IComponent component = i switch
                {
                    0 => new FaceFloor(polygonalFace3D),
                    1 => new SurfaceRoof(polygonalFace3D),
                    _ => new SurfaceWall(polygonalFace3D)
                };

                result.Add((component, rings[i].Normal));
            }

            return result;
        }
    }
}
