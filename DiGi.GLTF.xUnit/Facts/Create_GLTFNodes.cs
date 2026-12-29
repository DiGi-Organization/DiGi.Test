using DiGi.Core.Classes;
using DiGi.Core.Interfaces;
using DiGi.Geometry.Object.Core.Interfaces;
using DiGi.Geometry.Planar.Classes;
using DiGi.Geometry.Planar.Interfaces;
using DiGi.Geometry.Spatial.Classes;
using DiGi.Geometry.Spatial.Interfaces;
using DiGi.Geometry.Visual.Core.Classes;
using DiGi.Geometry.Visual.Core.Interfaces;
using DiGi.Geometry.Visual.Planar.Classes;
using DiGi.Geometry.Visual.Planar.Interfaces;
using DiGi.Geometry.Visual.Spatial.Classes;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;

namespace DiGi.GLTF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Create.GLTFNodes(IGeometry3D?, string?, string?, double)"/> and the 2D overload: surfaces are filled, curves (closed polygons included) are outlines, points are points, 2D geometry lands at z = 0, and an unbounded <see cref="Line3D"/> is one segment <see cref="Constants.Default.Line3DLength"/> long centred on its origin, in <see cref="Constants.Default.CurveColor"/> at <see cref="Constants.Default.Line3DOpacity"/>.
        /// </summary>
        [Fact]
        public void Create_GLTFNodes_Geometry()
        {
            Polygon3D? polygon3D = Geometry.Spatial.Create.Polygon3D([new Point3D(0, 0, 1), new Point3D(10, 0, 1), new Point3D(10, 10, 1), new Point3D(0, 10, 1)]);
            Assert.NotNull(polygon3D);

            Classes.GLTFNode gLTFNode_Point = Assert.Single(GLTF.Create.GLTFNodes(new Point3D(1, 2, 3), "point", null)!);
            Assert.Null(gLTFNode_Point.Mesh3D);
            Assert.Null(gLTFNode_Point.LineSets);
            Assert.Single(Assert.Single(gLTFNode_Point.PointSets!).Point3Ds!);
            Assert.Equal("Point3D", gLTFNode_Point.Name);
            Assert.Equal("point", gLTFNode_Point.Reference);

            Classes.GLTFNode gLTFNode_Segment = Assert.Single(GLTF.Create.GLTFNodes(new Segment3D(new Point3D(0, 0, 0), new Point3D(1, 0, 0)), "segment", null)!);
            Assert.Single(Assert.Single(gLTFNode_Segment.LineSets!).Segment3Ds!);

            Classes.GLTFNode gLTFNode_Polyline = Assert.Single(GLTF.Create.GLTFNodes(new Polyline3D([new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(1, 1, 0), new Point3D(0, 1, 0)]), "polyline", null)!);
            Assert.Equal(3, Assert.Single(gLTFNode_Polyline.LineSets!).Segment3Ds!.Count);

            Classes.GLTFNode gLTFNode_Polygon = Assert.Single(GLTF.Create.GLTFNodes(polygon3D!, "polygon", "{\"A\":1}")!);
            Assert.Null(gLTFNode_Polygon.Mesh3D);
            Assert.Equal(4, Assert.Single(gLTFNode_Polygon.LineSets!).Segment3Ds!.Count);
            Assert.Equal("{\"A\":1}", gLTFNode_Polygon.Properties);

            Classes.GLTFNode gLTFNode_Face = Assert.Single(GLTF.Create.GLTFNodes(new PolygonalFace3D(polygon3D), "face", null)!);
            Assert.NotNull(gLTFNode_Face.Mesh3D);
            Assert.True(gLTFNode_Face.Mesh3D!.TrianglesCount >= 2);
            Assert.Null(gLTFNode_Face.LineSets);

            Mesh3D mesh3D = new(
                [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(0, 1, 0), new Point3D(0, 0, 1)],
                [new int[] { 0, 2, 1 }, new int[] { 0, 1, 3 }, new int[] { 1, 2, 3 }, new int[] { 0, 3, 2 }]);
            Classes.GLTFNode gLTFNode_Mesh = Assert.Single(GLTF.Create.GLTFNodes(mesh3D, "mesh", null)!);
            Assert.Equal(4, gLTFNode_Mesh.Mesh3D!.TrianglesCount);

            Classes.GLTFNode gLTFNode_Line3D = Assert.Single(GLTF.Create.GLTFNodes(new Line3D(new Point3D(1, 2, 0), new Vector3D(0, 3, 0)), "line", null)!);
            Assert.Equal("Line3D", gLTFNode_Line3D.Name);
            Assert.Null(gLTFNode_Line3D.Mesh3D);
            Assert.Null(gLTFNode_Line3D.PointSets);
            Classes.GLTFLineSet gLTFLineSet_Line3D = Assert.Single(gLTFNode_Line3D.LineSets!);
            Segment3D segment3D_Line3D = Assert.Single(gLTFLineSet_Line3D.Segment3Ds!);
            Assert.Equal(Constants.Default.Line3DLength, segment3D_Line3D.Length, 9);
            Assert.Equal(1, segment3D_Line3D.Mid()!.X, 9);
            Assert.Equal(2, segment3D_Line3D.Mid()!.Y, 9);
            Assert.Equal(0, segment3D_Line3D.Start!.X - segment3D_Line3D.End!.X, 9);
            Assert.Equal(new Color(Constants.Default.CurveColor), gLTFLineSet_Line3D.Color);
            Assert.Equal(Constants.Default.Line3DOpacity, gLTFLineSet_Line3D.Opacity, 9);

            Assert.Null(GLTF.Create.GLTFNodes(new Line3D(new Point3D(0, 0, 0), new Vector3D(0, 0, 0)), "line", null));
            Assert.Null(GLTF.Create.GLTFNodes((IGeometry3D?)null, "null", null));

            Polygon2D polygon2D = new([new Point2D(0, 0), new Point2D(5, 0), new Point2D(5, 5)]);
            Classes.GLTFNode gLTFNode_Polygon2D = Assert.Single(GLTF.Create.GLTFNodes(polygon2D, "polygon2D", null)!);
            Assert.Equal("Polygon2D", gLTFNode_Polygon2D.Name);
            foreach (Segment3D segment3D in Assert.Single(gLTFNode_Polygon2D.LineSets!).Segment3Ds!)
            {
                Assert.Equal(0, segment3D.Start!.Z, 9);
                Assert.Equal(0, segment3D.End!.Z, 9);
            }
        }

        /// <summary>
        /// Tests <see cref="Create.GLTFNodes(IVisual?, string?, string?, double)"/> and the visual collection, visual object and geometry object overloads: appearance colour, opacity and thickness reach the sets, a face with edge appearance gives one node with a surface and an edge line set, a hidden visual gives null and is not visible, and collections give one node per visual with "/&lt;i&gt;" references.
        /// </summary>
        [Fact]
        public void Create_GLTFNodes_Visual()
        {
            Polygon3D? polygon3D = Geometry.Spatial.Create.Polygon3D([new Point3D(0, 0, 0), new Point3D(10, 0, 0), new Point3D(10, 10, 0), new Point3D(0, 10, 0)]);
            Assert.NotNull(polygon3D);

            Color red = new(byte.MaxValue, byte.MaxValue, 0, 0);
            Color blue = new(byte.MaxValue, 0, 0, byte.MaxValue);

            VisualPolygonal3D visualPolygonal3D = new(polygon3D, new CurveAppearance(red, 3));
            Classes.GLTFNode gLTFNode_Polygonal = Assert.Single(GLTF.Create.GLTFNodes(visualPolygonal3D, "polygonal", null)!);
            Classes.GLTFLineSet gLTFLineSet = Assert.Single(gLTFNode_Polygonal.LineSets!);
            Assert.Equal(byte.MaxValue, gLTFLineSet.Color!.Red);
            Assert.Equal(0, gLTFLineSet.Color.Blue);
            Assert.Equal(3, gLTFLineSet.Thickness);
            Assert.Equal("VisualPolygonal3D", gLTFNode_Polygonal.Name);

            VisualPoint3D visualPoint3D = new(new Point3D(1, 1, 1), new PointAppearance(blue, 8));
            Classes.GLTFPointSet gLTFPointSet = Assert.Single(Assert.Single(GLTF.Create.GLTFNodes(visualPoint3D, "point", null)!).PointSets!);
            Assert.Equal(8, gLTFPointSet.Size);
            Assert.Equal(byte.MaxValue, gLTFPointSet.Color!.Blue);

            FaceAppearance faceAppearance = new(new Color(byte.MaxValue, 200, 200, 200), blue, 2)
            {
                Opacity = 0.5
            };
            VisualPolygonalFace3D visualPolygonalFace3D = new(new PolygonalFace3D(polygon3D), faceAppearance);
            Classes.GLTFNode gLTFNode_Face = Assert.Single(GLTF.Create.GLTFNodes(visualPolygonalFace3D, "face", null)!);
            Assert.NotNull(gLTFNode_Face.Mesh3D);
            Assert.Equal(0.5, gLTFNode_Face.Opacity);
            Assert.Equal(200, gLTFNode_Face.Color!.Red);
            Classes.GLTFLineSet gLTFLineSet_Edge = Assert.Single(gLTFNode_Face.LineSets!);
            Assert.Equal(byte.MaxValue, gLTFLineSet_Edge.Color!.Blue);
            Assert.Equal(2, gLTFLineSet_Edge.Thickness);
            Assert.Equal(4, gLTFLineSet_Edge.Segment3Ds!.Count);

            PointAppearance pointAppearance_Hidden = new(blue, 8)
            {
                Visible = false
            };
            VisualPoint3D visualPoint3D_Hidden = new(new Point3D(0, 0, 0), pointAppearance_Hidden);
            Assert.Null(GLTF.Create.GLTFNodes(visualPoint3D_Hidden, "hidden", null));
            Assert.False(GLTF.Query.IsVisible(visualPoint3D_Hidden));
            Assert.True(GLTF.Query.IsVisible(visualPoint3D));
            Assert.True(GLTF.Query.IsVisible(new Point3D(0, 0, 0)));

            VisualCollection2D visualCollection2D = new(
            [
                new VisualPolygon2D(new Polygon2D([new Point2D(0, 0), new Point2D(1, 0), new Point2D(1, 1)]), new CurveAppearance(red, 1)),
                new VisualPolygon2D(new Polygon2D([new Point2D(2, 0), new Point2D(3, 0), new Point2D(3, 1)]), new CurveAppearance(blue, 1))
            ]);
            List<Classes.GLTFNode>? gLTFNodes_Collection = GLTF.Create.GLTFNodes(visualCollection2D, "0:/items/3", null);
            Assert.NotNull(gLTFNodes_Collection);
            Assert.Equal(2, gLTFNodes_Collection!.Count);
            Assert.Equal("0:/items/3/0", gLTFNodes_Collection[0].Reference);
            Assert.Equal("0:/items/3/1", gLTFNodes_Collection[1].Reference);
            Assert.NotNull(gLTFNodes_Collection[0].Properties);

            Category category = new("Wall");
            VisualObject<VisualPolygonal3D, Category> visualObject = new(visualPolygonal3D, category);
            Classes.GLTFNode gLTFNode_VisualObject = Assert.Single(GLTF.Create.GLTFNodes((IVisualObject)visualObject, "object", null)!);
            Assert.Equal(Core.Convert.ToSystem_String(category), gLTFNode_VisualObject.Properties);
            Assert.Single(gLTFNode_VisualObject.LineSets!);

            Classes.GLTFNode gLTFNode_GeometryObject = Assert.Single(GLTF.Create.GLTFNodes((IGeometryObject)visualPolygonal3D, "geometry", null)!);
            Classes.GLTFLineSet gLTFLineSet_GeometryObject = Assert.Single(gLTFNode_GeometryObject.LineSets!);
            Assert.Equal(4, gLTFLineSet_GeometryObject.Segment3Ds!.Count);

            // The geometry-object overload ignores the appearance: default colour and viewer default thickness.
            Assert.NotEqual(byte.MaxValue, gLTFLineSet_GeometryObject.Color!.Red);
            Assert.True(double.IsNaN(gLTFLineSet_GeometryObject.Thickness));

            Assert.Single(GLTF.Create.GLTFNodes((ISerializableObject)visualPolygonal3D, "dispatch", null)!);
        }

        /// <summary>
        /// Tests <see cref="Query.IsGLTFConvertible(System.Type?)"/>: true for every geometry and visual interface and for <see cref="Classes.GLTFNode"/>, false for other types.
        /// </summary>
        [Fact]
        public void Query_IsGLTFConvertible()
        {
            foreach (System.Type type in new System.Type[] { typeof(IVisual), typeof(IVisualCollection), typeof(IVisualObject), typeof(IGeometryObject), typeof(IGeometry3D), typeof(IGeometry2D), typeof(Classes.GLTFNode), typeof(VisualPoint3D), typeof(Polygon2D), typeof(Point3D) })
            {
                Assert.True(GLTF.Query.IsGLTFConvertible(type), type.Name);
            }

            Assert.False(GLTF.Query.IsGLTFConvertible(typeof(string)));
            Assert.False(GLTF.Query.IsGLTFConvertible(typeof(Category)));
            Assert.False(GLTF.Query.IsGLTFConvertible(null));
        }

        /// <summary>
        /// Tests <see cref="Create.GLTFScene(IEnumerable{JsonNode?}?, string?, out Classes.GLTFConversionSummary?, double, System.Threading.CancellationToken)"/> on a mixed document: drawn, not drawn and hidden counts, unique "&lt;document&gt;:&lt;pointer&gt;" references, a second document prefixed 1, and a null scene with a summary when nothing is drawable.
        /// <para>The document is written to the reports directory as View3D_Mixed.json; DiGi.Test/files/View3D_Mixed.json is a copy of it shared with the JSON 3D View site.</para>
        /// </summary>
        [Fact]
        public void Create_GLTFScene_JsonNodes()
        {
            JsonObject jsonObject = Create_GLTFScene_JsonNodes_Document();

            string? pathReports = Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly());
            if (!string.IsNullOrWhiteSpace(pathReports))
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(pathReports, "View3D_Mixed.json"), jsonObject.ToJsonString(new System.Text.Json.JsonSerializerOptions() { WriteIndented = true, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() }));
            }

            Classes.GLTFScene? gLTFScene = GLTF.Create.GLTFScene([jsonObject, Create_GLTFScene_JsonNodes_Document()], "mixed", out Classes.GLTFConversionSummary? gLTFConversionSummary);
            Assert.NotNull(gLTFScene);
            Assert.NotNull(gLTFConversionSummary);

            Dictionary<string, int> drawn = gLTFConversionSummary!.Drawn!;
            Assert.Equal(2, drawn["VisualPolygonal3D"]);
            Assert.Equal(2, drawn["VisualPoint3D"]);
            Assert.Equal(2, drawn["VisualPolygonalFace3D"]);
            Assert.Equal(2, drawn["Polygon3D"]);
            Assert.Equal(2, drawn["Polygon2D"]);
            Assert.Equal(4, drawn["VisualPolygon2D"]);
            Assert.Equal(6, drawn.Count);
            Assert.Equal(2, Assert.Single(gLTFConversionSummary.NotDrawn!)!.Value);
            Assert.Equal("Plane", Assert.Single(gLTFConversionSummary.NotDrawn!).Key);
            Assert.Equal(2, gLTFConversionSummary.Hidden);

            List<Classes.GLTFNode> gLTFNodes = gLTFScene!.Nodes!;
            Assert.Equal(14, gLTFNodes.Count);

            HashSet<string> references = [];
            foreach (Classes.GLTFNode gLTFNode in gLTFNodes)
            {
                Assert.True(references.Add(gLTFNode.Reference!), gLTFNode.Reference);
            }

            Assert.Equal(7, gLTFNodes.FindAll(x => x.Reference!.StartsWith("0:/", System.StringComparison.Ordinal)).Count);
            Assert.Equal(7, gLTFNodes.FindAll(x => x.Reference!.StartsWith("1:/", System.StringComparison.Ordinal)).Count);
            Assert.Contains(gLTFNodes, x => x.Reference == "0:/nested/deep/0/1");

            Classes.GLTFScene? gLTFScene_Empty = GLTF.Create.GLTFScene([new JsonObject { ["a"] = 1 }], "empty", out Classes.GLTFConversionSummary? gLTFConversionSummary_Empty);
            Assert.Null(gLTFScene_Empty);
            Assert.NotNull(gLTFConversionSummary_Empty);
            Assert.Empty(gLTFConversionSummary_Empty!.Drawn!);
        }

        private static JsonObject Create_GLTFScene_JsonNodes_Document()
        {
            Polygon3D? polygon3D = Geometry.Spatial.Create.Polygon3D([new Point3D(0, 0, 0), new Point3D(10, 0, 0), new Point3D(10, 10, 0), new Point3D(0, 10, 0)]);
            Polygon3D? polygon3D_Raised = Geometry.Spatial.Create.Polygon3D([new Point3D(0, 0, 5), new Point3D(10, 0, 5), new Point3D(10, 10, 5), new Point3D(0, 10, 5)]);

            Color red = new(byte.MaxValue, byte.MaxValue, 0, 0);
            Color blue = new(byte.MaxValue, 0, 0, byte.MaxValue);

            FaceAppearance faceAppearance = new(new Color(byte.MaxValue, 200, 200, 200), blue, 2)
            {
                Opacity = 0.5
            };

            PointAppearance pointAppearance_Hidden = new(blue, 8)
            {
                Visible = false
            };

            VisualCollection2D visualCollection2D = new(
            [
                new VisualPolygon2D(new Polygon2D([new Point2D(20, 0), new Point2D(25, 0), new Point2D(25, 5)]), new CurveAppearance(red, 1)),
                new VisualPolygon2D(new Polygon2D([new Point2D(30, 0), new Point2D(35, 0), new Point2D(35, 5)]), new CurveAppearance(blue, 1))
            ]);

            JsonArray items =
            [
                new VisualPolygonal3D(polygon3D_Raised, new CurveAppearance(red, 3)).ToJsonObject(),
                new VisualPoint3D(new Point3D(5, 5, 8), new PointAppearance(blue, 8)).ToJsonObject(),
                new VisualPolygonalFace3D(new PolygonalFace3D(polygon3D), faceAppearance).ToJsonObject(),
                new VisualPoint3D(new Point3D(0, 0, 0), pointAppearance_Hidden).ToJsonObject(),
                new Category("Not geometry").ToJsonObject(),
                Geometry.Spatial.Create.Plane(0)!.ToJsonObject(),
                visualCollection2D.ToJsonObject(),
            ];

            JsonArray deep =
            [
                new JsonArray(polygon3D_Raised!.ToJsonObject(), new Polygon2D([new Point2D(40, 0), new Point2D(45, 0), new Point2D(45, 5)]).ToJsonObject()),
            ];

            return new JsonObject
            {
                ["name"] = "JSON 3D View mixed fixture",
                ["items"] = items,
                ["nested"] = new JsonObject { ["deep"] = deep },
            };
        }
    }
}
