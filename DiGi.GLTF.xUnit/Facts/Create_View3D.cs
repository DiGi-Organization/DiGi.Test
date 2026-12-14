using DiGi.Core.Classes;
using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Spatial.Classes;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace DiGi.GLTF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Create.View3D(IEnumerable{JsonNode?}?, out string?, System.Threading.CancellationToken)"/> for a document collection holding drawable geometries.
        /// <para>Feeds a single document with a JSON array of a <see cref="Segment3D"/> and a <see cref="Polygon2D"/> and verifies that both objects are created with distinct <see cref="System.Guid"/> values and that the planar polygon is lifted to a <see cref="Polygon3D"/> placed in the Z == 0 plane.</para>
        /// </summary>
        [Fact]
        public void Create_View3D_Geometry()
        {
            Segment3D segment3D = new(new Point3D(0, 0, 0), new Point3D(1, 0, 0));
            List<Point2D> point2Ds = [new Point2D(0, 0), new Point2D(1, 0), new Point2D(1, 1)];
            Polygon2D polygon2D = new(point2Ds);

            JsonArray geometryJsonNodes =
            [
                JsonNode.Parse(Core.Convert.ToSystem_String(segment3D)!),
                JsonNode.Parse(Core.Convert.ToSystem_String(polygon2D)!)
            ];

            Classes.View3D? view3D = Create.View3D([geometryJsonNodes], out string? reason);
            Assert.NotNull(view3D);
            Assert.Null(reason);
            Assert.NotNull(view3D!.Objects);
            Assert.Equal(2, view3D.Objects!.Count);
            Assert.NotEqual(view3D.Objects[0].Guid, view3D.Objects[1].Guid);

            Polygon3D? polygon3D = view3D.Objects[1].Geometry as Polygon3D;
            Assert.NotNull(polygon3D);
            List<Point3D>? point3Ds = polygon3D!.GetPoints();
            Assert.NotNull(point3Ds);
            foreach (Point3D point3D in point3Ds!)
            {
                Assert.Equal(0, point3D.Z, 9);
            }
        }

        /// <summary>
        /// Tests <see cref="Create.View3D(IEnumerable{JsonNode?}?, out string?, System.Threading.CancellationToken)"/> for an already created <see cref="Classes.View3D"/>.
        /// <para>Verifies that the pass-through keeps the view name, the <see cref="Classes.GLTFCamera"/> name and the object identity, so the created object carries the very same <see cref="System.Guid"/> as the source object.</para>
        /// </summary>
        [Fact]
        public void Create_View3D_PassThrough()
        {
            Classes.View3DObject? view3DObject = Create.View3DObject(new Point3D(1, 2, 3), "Point");
            Assert.NotNull(view3DObject);

            Classes.GLTFCamera gLTFCamera = new("Camera 1", new Point3D(1, 1, 1), new Point3D(0, 0, 0), 50, false);
            Classes.View3D view3D = new("View 1", gLTFCamera, null, null, null, null, [view3DObject!]);

            JsonNode? jsonNode = JsonNode.Parse(Core.Convert.ToSystem_String(view3D)!);
            Assert.NotNull(jsonNode);

            Classes.View3D? view3D_Result = Create.View3D([jsonNode!], out string? reason);
            Assert.NotNull(view3D_Result);
            Assert.Null(reason);
            Assert.Equal("View 1", view3D_Result!.Name);
            Assert.NotNull(view3D_Result.Camera);
            Assert.Equal("Camera 1", view3D_Result.Camera!.Name);
            Assert.NotNull(view3D_Result.Objects);
            Assert.Single(view3D_Result.Objects!);
            Assert.Equal(view3DObject!.Guid, view3D_Result.Objects![0].Guid);
        }

        /// <summary>
        /// Tests <see cref="Create.View3D(IEnumerable{JsonNode?}?, out string?, System.Threading.CancellationToken)"/> for a document collection without any drawable geometry.
        /// <para>Feeds a segment and a <see cref="Classes.GLTFCamera"/> and verifies that nothing is created and that the reason names the camera type as the offending member.</para>
        /// </summary>
        [Fact]
        public void Create_View3D_NonGeometry()
        {
            Segment3D segment3D = new(new Point3D(0, 0, 0), new Point3D(1, 0, 0));
            Classes.GLTFCamera gLTFCamera = new("Camera", null, null, 50, true);

            JsonArray geometryJsonNodes =
            [
                JsonNode.Parse(Core.Convert.ToSystem_String(segment3D)!),
                JsonNode.Parse(Core.Convert.ToSystem_String(gLTFCamera)!)
            ];

            Classes.View3D? view3D = Create.View3D([geometryJsonNodes], out string? reason);
            Assert.Null(view3D);
            Assert.NotNull(reason);
            Assert.Contains("GLTFCamera", reason!);
        }

        /// <summary>
        /// Tests <see cref="Create.View3D(IEnumerable{JsonNode?}?, out string?, System.Threading.CancellationToken)"/> for empty and null input.
        /// <para>Verifies that an empty document collection is refused with <see cref="Constants.Reason.NothingDrawable"/> and that a null document collection is refused without throwing.</para>
        /// </summary>
        [Fact]
        public void Create_View3D_Empty()
        {
            Classes.View3D? view3D = Create.View3D([], out string? reason);
            Assert.Null(view3D);
            Assert.Equal(Constants.Reason.NothingDrawable, reason);

            view3D = Create.View3D(null, out reason);
            Assert.Null(view3D);
        }

        /// <summary>
        /// Tests <see cref="Create.GLTFNodes(Classes.View3DObject?, string?, string?, double)"/> for a planar <see cref="Classes.View3DObject"/>.
        /// <para>Verifies that the single node references the object <see cref="System.Guid"/>, that its three line sets hold exactly one unit segment each and that the point set count is one.</para>
        /// </summary>
        [Fact]
        public void Create_GLTFNodes_View3DObject_Plane()
        {
            Classes.View3DObject? view3DObject = Create.View3DObject(DiGi.Geometry.Spatial.Create.Plane(0));
            Assert.NotNull(view3DObject);

            List<Classes.GLTFNode>? gLTFNodes = Create.GLTFNodes(view3DObject, null, null);
            Assert.NotNull(gLTFNodes);
            Assert.Single(gLTFNodes!);

            Classes.GLTFNode gLTFNode = gLTFNodes![0];
            Assert.Equal(view3DObject!.Guid.ToString(), gLTFNode.Reference);

            Assert.NotNull(gLTFNode.LineSets);
            Assert.Equal(3, gLTFNode.LineSets!.Count);
            foreach (Classes.GLTFLineSet gLTFLineSet in gLTFNode.LineSets!)
            {
                Assert.NotNull(gLTFLineSet.Segment3Ds);
                Assert.Single(gLTFLineSet.Segment3Ds!);
                Assert.Equal(1, gLTFLineSet.Segment3Ds![0].Length, 9);
            }

            Assert.NotNull(gLTFNode.PointSets);
            Assert.Single(gLTFNode.PointSets!);
        }

        /// <summary>
        /// Tests <see cref="Create.GLTFNodes(Classes.View3DObject?, string?, string?, double)"/> for an infinite <see cref="Line3D"/> with no appearance.
        /// <para>Verifies that the single node references the object <see cref="System.Guid"/> and holds one line set of one segment <see cref="Constants.Default.Line3DLength"/> long, centred on the line origin along its direction, in <see cref="Constants.Default.CurveColor"/>.</para>
        /// </summary>
        [Fact]
        public void Create_GLTFNodes_View3DObject_Line3D()
        {
            Classes.View3DObject? view3DObject = Create.View3DObject(new Line3D(new Point3D(2, 3, 0), new Vector3D(1, 1, 0)));
            Assert.NotNull(view3DObject);

            Classes.GLTFNode gLTFNode = Assert.Single(Create.GLTFNodes(view3DObject, null, null)!);
            Assert.Equal(view3DObject!.Guid.ToString(), gLTFNode.Reference);
            Assert.Equal("Line3D", gLTFNode.Name);

            Classes.GLTFLineSet gLTFLineSet = Assert.Single(gLTFNode.LineSets!);
            Segment3D segment3D = Assert.Single(gLTFLineSet.Segment3Ds!);
            Assert.Equal(Constants.Default.Line3DLength, segment3D.Length, 9);

            Point3D? point3D_Mid = segment3D.Mid();
            Assert.NotNull(point3D_Mid);
            Assert.Equal(2, point3D_Mid!.X, 9);
            Assert.Equal(3, point3D_Mid.Y, 9);
            Assert.Equal(0, point3D_Mid.Z, 9);

            Vector3D? vector3D = segment3D.Direction;
            Assert.NotNull(vector3D);
            Assert.Equal(vector3D!.X, vector3D.Y, 9);
            Assert.Equal(0, vector3D.Z, 9);

            Assert.Equal(new Color(Constants.Default.CurveColor), gLTFLineSet.Color);
        }

        /// <summary>
        /// Tests the default colours of <see cref="Create.GLTFNode(Geometry.Spatial.Interfaces.IGeometry3D?, Geometry.Visual.Core.Interfaces.IAppearance?, string?, string?, string?, double)"/> with no appearance.
        /// <para>Verifies that a segment and a point at Z = 0 use <see cref="Constants.Default.CurveColor"/>, the amber #d9822b that reads on the viewer's #44464c ground plate, and that a face uses <see cref="Constants.Default.SurfaceColor"/>.</para>
        /// </summary>
        [Fact]
        public void Create_GLTFNode_DefaultColors()
        {
            Color color_Curve = new(Constants.Default.CurveColor);
            Assert.Equal(byte.MaxValue, color_Curve.Alpha);
            Assert.Equal(217, color_Curve.Red);
            Assert.Equal(130, color_Curve.Green);
            Assert.Equal(43, color_Curve.Blue);

            Color color_Surface = new(Constants.Default.SurfaceColor);
            Assert.Equal(new Color(byte.MaxValue, 210, 210, 215), color_Surface);

            Classes.GLTFNode? gLTFNode_Segment = Create.GLTFNode(new Segment3D(new Point3D(0, 0, 0), new Point3D(5, 0, 0)), null, "Segment3D", "segment", null);
            Assert.NotNull(gLTFNode_Segment);
            Assert.Equal(color_Curve, Assert.Single(gLTFNode_Segment!.LineSets!).Color);

            Classes.GLTFNode? gLTFNode_Point = Create.GLTFNode(new Point3D(0, 0, 0), null, "Point3D", "point", null);
            Assert.NotNull(gLTFNode_Point);
            Assert.Equal(color_Curve, Assert.Single(gLTFNode_Point!.PointSets!).Color);

            Polygon3D? polygon3D = DiGi.Geometry.Spatial.Create.Polygon3D([new Point3D(0, 0, 0), new Point3D(5, 0, 0), new Point3D(5, 5, 0)]);
            Classes.GLTFNode? gLTFNode_Face = Create.GLTFNode(new PolygonalFace3D(polygon3D), null, "PolygonalFace3D", "face", null);
            Assert.NotNull(gLTFNode_Face);
            Assert.Equal(color_Surface, gLTFNode_Face!.Color);
        }

        /// <summary>
        /// Tests <see cref="Create.GLTFScene(Classes.View3D?, double, System.Threading.CancellationToken)"/> for a <see cref="Classes.View3D"/> with two objects and a camera.
        /// <para>Verifies that the scene is created and that its two nodes reference the very <see cref="System.Guid"/> strings of the source objects.</para>
        /// </summary>
        [Fact]
        public void Create_GLTFScene_View3D()
        {
            Classes.View3DObject? point3DObject = Create.View3DObject(new Point3D(1, 2, 3), "Point");
            Assert.NotNull(point3DObject);

            Classes.View3DObject? segment3DObject = Create.View3DObject(new Segment3D(new Point3D(0, 0, 0), new Point3D(1, 0, 0)), "Segment");
            Assert.NotNull(segment3DObject);

            Classes.GLTFCamera gLTFCamera = new("Camera 1", new Point3D(1, 1, 1), new Point3D(0, 0, 0), 50, false);
            Classes.View3D view3D = new("View 1", gLTFCamera, null, null, null, null, [point3DObject!, segment3DObject!]);

            Classes.GLTFScene? gLTFScene = Create.GLTFScene(view3D);
            Assert.NotNull(gLTFScene);
            Assert.NotNull(gLTFScene!.Nodes);
            Assert.Equal(2, gLTFScene.Nodes!.Count);
            Assert.Equal(point3DObject!.Guid.ToString(), gLTFScene.Nodes[0].Reference);
            Assert.Equal(segment3DObject!.Guid.ToString(), gLTFScene.Nodes[1].Reference);
        }
    }
}