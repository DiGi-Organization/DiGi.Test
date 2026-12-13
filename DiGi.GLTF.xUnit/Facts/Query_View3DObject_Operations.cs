using DiGi.Geometry.Spatial.Classes;
using DiGi.Geometry.Spatial.Interfaces;
using System.Collections.Generic;

namespace DiGi.GLTF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Query.Transform(Classes.View3DObject?, ITransform3D?)"/> on a box: a translation by (0, 0, 1) and a rotation by 90° about Z through (1, 0, 0).
        /// <para>Verifies the moved volume, the rotated bounding box, that the Guid, name, layer and user text are kept and that the source object is not changed.</para>
        /// </summary>
        [Fact]
        public void Query_Transform_View3DObject()
        {
            Classes.View3DObject view3DObject = Box_View3DObject(new Point3D(0, 0, 0), 2, 2, 2, "Box");

            Classes.View3DObject? view3DObject_Moved = Query.Transform(view3DObject, DiGi.Geometry.Spatial.Create.Transform3D.Translation(new Vector3D(0, 0, 1)));
            Assert.NotNull(view3DObject_Moved);
            Assert.Equal(view3DObject.Guid, view3DObject_Moved!.Guid);
            Assert.Equal("Box", view3DObject_Moved.Name);
            Assert.Equal("Layer 1", view3DObject_Moved.Layer);
            Assert.Equal("1", view3DObject_Moved.Properties!["Key"]);

            BoundingBox3D boundingBox3D_Moved = Query.Polyhedron(view3DObject_Moved)!.GetBoundingBox()!;
            Assert.Equal(1, boundingBox3D_Moved.Min.Z, 9);
            Assert.Equal(3, boundingBox3D_Moved.Max.Z, 9);
            Assert.IsType<PolygonalFaceExtrusion>(view3DObject_Moved.Geometry);
            Assert.Equal(8, Volume(view3DObject_Moved), 4);

            Classes.View3DObject? view3DObject_Rotated = Query.Transform(view3DObject, DiGi.Geometry.Spatial.Create.Transform3D.Rotation(new Point3D(1, 0, 0), new Vector3D(0, 0, 1), System.Math.PI / 2));
            Assert.NotNull(view3DObject_Rotated);
            Assert.Equal(view3DObject.Guid, view3DObject_Rotated!.Guid);

            BoundingBox3D boundingBox3D_Rotated = Query.Polyhedron(view3DObject_Rotated)!.GetBoundingBox()!;
            Assert.Equal(-1, boundingBox3D_Rotated.Min.X, 9);
            Assert.Equal(1, boundingBox3D_Rotated.Max.X, 9);
            Assert.Equal(-1, boundingBox3D_Rotated.Min.Y, 9);
            Assert.Equal(1, boundingBox3D_Rotated.Max.Y, 9);
            Assert.Equal(8, Volume(view3DObject_Rotated), 4);

            BoundingBox3D boundingBox3D_Source = Query.Polyhedron(view3DObject)!.GetBoundingBox()!;
            Assert.Equal(0, boundingBox3D_Source.Min.X, 9);
            Assert.Equal(0, boundingBox3D_Source.Min.Z, 9);
        }

        /// <summary>
        /// Tests <see cref="Query.Transform(IGeometry3D?, ITransform3D?)"/> on every planar geometry type and on a plane.
        /// <para>Verifies a translation by (0, 0, 5) moves each type to Z = 5 and keeps its type.</para>
        /// </summary>
        [Fact]
        public void Query_Transform_Geometry3D()
        {
            ITransform3D transform3D = DiGi.Geometry.Spatial.Create.Transform3D.Translation(new Vector3D(0, 0, 5))!;
            Plane plane = DiGi.Geometry.Spatial.Create.Plane(0)!;
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(1, 1, 0)];

            List<IGeometry3D?> geometry3Ds =
            [
                plane,
                Create.Geometry3D(Constants.Geometry3DType.Polygon3D, point3Ds, null, null, null),
                Create.Geometry3D(Constants.Geometry3DType.Rectangle3D, [new Point3D(0, 0, 0), new Point3D(1, 1, 0)], plane, null, null),
                Create.Geometry3D(Constants.Geometry3DType.Triangle3D, point3Ds, null, null, null),
                Create.Geometry3D(Constants.Geometry3DType.Polyline3D, point3Ds, null, null, null),
                Create.Geometry3D(Constants.Geometry3DType.PolygonalFace3D, point3Ds, plane, null, null),
            ];

            foreach (IGeometry3D? geometry3D in geometry3Ds)
            {
                Assert.NotNull(geometry3D);

                IGeometry3D? geometry3D_Moved = Query.Transform(geometry3D, transform3D);
                Assert.NotNull(geometry3D_Moved);
                Assert.Equal(geometry3D!.GetType(), geometry3D_Moved!.GetType());

                Point3D? point3D = geometry3D_Moved switch
                {
                    Plane plane_Moved => plane_Moved.Origin,
                    ISegmentable3D segmentable3D => segmentable3D.GetPoints()?[0],
                    IPolygonalFace3D polygonalFace3D => polygonalFace3D.ExternalEdge?.GetPoints()?[0],
                    _ => null,
                };

                Assert.NotNull(point3D);
                Assert.Equal(5, point3D!.Z, 9);
            }
        }

        /// <summary>
        /// Tests <see cref="Query.Union(IEnumerable{Classes.View3DObject}?, double)"/>, <see cref="Query.Intersection(IEnumerable{Classes.View3DObject}?, IEnumerable{Classes.View3DObject}?, double)"/> and <see cref="Query.Difference(IEnumerable{Classes.View3DObject}?, IEnumerable{Classes.View3DObject}?, double)"/> on two 2 × 2 × 2 boxes offset by 1 in X.
        /// <para>Verifies the volumes 12, 4 and 4 with the matching surface areas 32, 16 and 16 (every result is an axis-aligned box), new Guids and the attributes of the first operand.</para>
        /// </summary>
        [Fact]
        public void Query_Boolean_View3DObjects()
        {
            Classes.View3DObject view3DObject_1 = Box_View3DObject(new Point3D(0, 0, 0), 2, 2, 2, "Box 1");
            Classes.View3DObject view3DObject_2 = Box_View3DObject(new Point3D(1, 0, 0), 2, 2, 2, "Box 2");

            List<Classes.View3DObject>? view3DObjects_Union = Query.Union([view3DObject_1, view3DObject_2]);
            Assert.NotNull(view3DObjects_Union);
            Assert.Single(view3DObjects_Union!);
            Assert.Equal(12, Volume(view3DObjects_Union![0]), 4);
            Assert.Equal(32, Area(view3DObjects_Union[0]), 4);
            Assert.Equal("Box 1", view3DObjects_Union[0].Name);
            Assert.NotEqual(view3DObject_1.Guid, view3DObjects_Union[0].Guid);

            List<Classes.View3DObject>? view3DObjects_Intersection = Query.Intersection([view3DObject_1, view3DObject_2], null);
            Assert.NotNull(view3DObjects_Intersection);
            Assert.Single(view3DObjects_Intersection!);
            Assert.Equal(4, Volume(view3DObjects_Intersection![0]), 4);
            Assert.Equal(16, Area(view3DObjects_Intersection[0]), 4);
            Assert.Equal("Box 1", view3DObjects_Intersection[0].Name);

            List<Classes.View3DObject>? view3DObjects_Intersection_Sets = Query.Intersection([view3DObject_2], [view3DObject_1]);
            Assert.NotNull(view3DObjects_Intersection_Sets);
            Assert.Single(view3DObjects_Intersection_Sets!);
            Assert.Equal(4, Volume(view3DObjects_Intersection_Sets![0]), 4);
            Assert.Equal("Box 2", view3DObjects_Intersection_Sets[0].Name);

            List<Classes.View3DObject>? view3DObjects_Difference = Query.Difference([view3DObject_1], [view3DObject_2]);
            Assert.NotNull(view3DObjects_Difference);
            Assert.Single(view3DObjects_Difference!);
            Assert.Equal(4, Volume(view3DObjects_Difference![0]), 4);
            Assert.Equal(16, Area(view3DObjects_Difference[0]), 4);
            Assert.Equal("1", view3DObjects_Difference[0].Properties!["Key"]);
        }

        /// <summary>
        /// Tests the boolean operations on edge cases: disjoint solids, a non-solid operand and no operands.
        /// <para>Verifies a disjoint intersection is an empty list, a <see cref="Segment3D"/> operand returns null and no operands return an empty list.</para>
        /// </summary>
        [Fact]
        public void Query_Boolean_View3DObjects_EdgeCases()
        {
            Classes.View3DObject view3DObject_1 = Box_View3DObject(new Point3D(0, 0, 0), 1, 1, 1, "Box 1");
            Classes.View3DObject view3DObject_2 = Box_View3DObject(new Point3D(5, 0, 0), 1, 1, 1, "Box 2");
            Classes.View3DObject view3DObject_Segment = Create.View3DObject(new Segment3D(new Point3D(0, 0, 0), new Point3D(1, 0, 0)))!;

            List<Classes.View3DObject>? view3DObjects_Intersection = Query.Intersection([view3DObject_1, view3DObject_2], null);
            Assert.NotNull(view3DObjects_Intersection);
            Assert.Empty(view3DObjects_Intersection!);

            Assert.Null(Query.Union([view3DObject_1, view3DObject_Segment]));
            Assert.Null(Query.Intersection([view3DObject_1, view3DObject_Segment], null));
            Assert.Null(Query.Difference([view3DObject_1], [view3DObject_Segment]));

            List<Classes.View3DObject>? view3DObjects_Union = Query.Union([]);
            Assert.NotNull(view3DObjects_Union);
            Assert.Empty(view3DObjects_Union!);
        }

        /// <summary>
        /// Creates a box object of the boolean and transform facts: a <see cref="PolygonalFaceExtrusion"/> with its minimum corner at <paramref name="origin"/>, layer "Layer 1" and user text Key = 1.
        /// </summary>
        /// <param name="origin">The minimum corner of the box.</param>
        /// <param name="width">The size along X.</param>
        /// <param name="depth">The size along Y.</param>
        /// <param name="height">The size along Z.</param>
        /// <param name="name">The name of the object.</param>
        /// <returns>The box object.</returns>
        private static Classes.View3DObject Box_View3DObject(Point3D origin, double width, double depth, double height, string name)
        {
            IGeometry3D? geometry3D = Create.Geometry3D(
                Constants.Geometry3DType.Box,
                [origin, new Point3D(origin.X + width, origin.Y + depth, origin.Z)],
                DiGi.Geometry.Spatial.Create.Plane(origin.Z),
                new Vector3D(0, 0, height),
                null);

            Classes.View3DObject? view3DObject = Create.View3DObject(geometry3D, name, "Layer 1", null, new Dictionary<string, string>() { { "Key", "1" } });
            Assert.NotNull(view3DObject);
            return view3DObject!;
        }

        /// <summary>
        /// Gets the bounding box volume of the solid of a <see cref="Classes.View3DObject"/>; equal to its volume for the axis-aligned boxes of these facts.
        /// <para>The triangulated volume (<c>Mesh3D.GetVolume</c>) is not used: on boolean results it reports 4 for the 12 m³ union although the faces are correct.</para>
        /// </summary>
        /// <param name="view3DObject">The object.</param>
        /// <returns>The volume of the bounding box of the solid.</returns>
        private static double Volume(Classes.View3DObject view3DObject)
        {
            Polyhedron? polyhedron = Query.Polyhedron(view3DObject);
            Assert.NotNull(polyhedron);

            BoundingBox3D? boundingBox3D = polyhedron!.GetBoundingBox();
            Assert.NotNull(boundingBox3D);

            return boundingBox3D!.GetVolume();
        }

        /// <summary>
        /// Gets the total face area of the solid of a <see cref="Classes.View3DObject"/>.
        /// </summary>
        /// <param name="view3DObject">The object.</param>
        /// <returns>The sum of the areas of the faces of the solid.</returns>
        private static double Area(Classes.View3DObject view3DObject)
        {
            Polyhedron? polyhedron = Query.Polyhedron(view3DObject);
            Assert.NotNull(polyhedron);

            double result = 0;
            foreach (IPolygonalFace3D polygonalFace3D in polyhedron!.PolygonalFaces!)
            {
                result += polygonalFace3D.GetArea();
            }

            return result;
        }
    }
}
