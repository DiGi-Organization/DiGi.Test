using DiGi.Core.Classes;
using DiGi.Geometry.Spatial.Classes;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;

namespace DiGi.GLTF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the batched payload the viewer browser check of DiGi.GLTF.WebAPI#1 loads, and writes it to the reports directory as GLTFViewer_LinesPointsMesh.glb.
        /// <para>Three objects: a red line set of thickness 6 px, a blue point set of size 10 px and a grey box whose own green edge set (thickness 3 px) makes it a two-part object. The objectMap must hold three entries with one, one and two ranges (mesh + lines) and the node extras the batch kinds and pixel sizes. The View3D_Mixed.json fixture is written next to it as View3D_Mixed.glb.</para>
        /// </summary>
        [Fact]
        public void ToSystem_Bytes_Batched_ViewerFixture()
        {
            Classes.GLTFLineSet gLTFLineSet = new(
                [new Segment3D(new Point3D(0, 0, 0), new Point3D(20, 0, 0)), new Segment3D(new Point3D(20, 0, 0), new Point3D(20, 10, 0))],
                new Color(byte.MaxValue, byte.MaxValue, 0, 0),
                1,
                6);

            Classes.GLTFPointSet gLTFPointSet = new(
                [new Point3D(0, 15, 0), new Point3D(5, 15, 0), new Point3D(10, 15, 0), new Point3D(15, 15, 0)],
                new Color(byte.MaxValue, 0, 0, byte.MaxValue),
                1,
                10);

            List<Point3D> point3Ds_Box = [
                new Point3D(25, 0, 0), new Point3D(30, 0, 0), new Point3D(30, 5, 0), new Point3D(25, 5, 0),
                new Point3D(25, 0, 5), new Point3D(30, 0, 5), new Point3D(30, 5, 5), new Point3D(25, 5, 5)];

            // Outward-facing triangles (counter-clockwise seen from outside).
            Mesh3D mesh3D = new(
                point3Ds_Box,
                [
                    new int[] { 0, 2, 1 }, new int[] { 0, 3, 2 },
                    new int[] { 4, 5, 6 }, new int[] { 4, 6, 7 },
                    new int[] { 0, 1, 5 }, new int[] { 0, 5, 4 },
                    new int[] { 1, 2, 6 }, new int[] { 1, 6, 5 },
                    new int[] { 2, 3, 7 }, new int[] { 2, 7, 6 },
                    new int[] { 3, 0, 4 }, new int[] { 3, 4, 7 }
                ]);

            List<Segment3D> segment3Ds_Edges = [];
            for (int i = 0; i < 4; i++)
            {
                segment3Ds_Edges.Add(new Segment3D(point3Ds_Box[i], point3Ds_Box[(i + 1) % 4]));
                segment3Ds_Edges.Add(new Segment3D(point3Ds_Box[i + 4], point3Ds_Box[((i + 1) % 4) + 4]));
                segment3Ds_Edges.Add(new Segment3D(point3Ds_Box[i], point3Ds_Box[i + 4]));
            }

            Classes.GLTFLineSet gLTFLineSet_Edges = new(segment3Ds_Edges, new Color(byte.MaxValue, 0, 160, 0), 1, 3);

            Classes.GLTFNode gLTFNode_Lines = new("Lines", "lines", null, null, 1, "{\"Kind\":\"lines\"}", [gLTFLineSet], null);
            Classes.GLTFNode gLTFNode_Points = new("Points", "points", null, null, 1, "{\"Kind\":\"points\"}", null, [gLTFPointSet]);
            Classes.GLTFNode gLTFNode_Box = new("Box", "box", mesh3D, new Color(byte.MaxValue, 200, 200, 200), 1, "{\"Kind\":\"box\"}", [gLTFLineSet_Edges], null);

            Classes.GLTFScene? gLTFScene = new List<Classes.GLTFNode> { gLTFNode_Lines, gLTFNode_Points, gLTFNode_Box }.GLTFScene("viewer fixture");
            Assert.NotNull(gLTFScene);

            byte[]? glb = gLTFScene!.ToSystem_Bytes(true);
            Assert.NotNull(glb);

            JsonObject jsonObject = ToSystem_Bytes_Batched_LinesAndPoints_Json(glb!);

            JsonArray objectMap = jsonObject["scenes"]![0]!["extras"]!["objectMap"]!.AsArray();
            Assert.Equal(3, objectMap.Count);
            Assert.Equal("lines", Assert.Single(objectMap[0]!["ranges"]!.AsArray())!["kind"]!.GetValue<string>());
            Assert.Equal("points", Assert.Single(objectMap[1]!["ranges"]!.AsArray())!["kind"]!.GetValue<string>());

            JsonArray ranges_Box = objectMap[2]!["ranges"]!.AsArray();
            Assert.Equal(2, ranges_Box.Count);
            Assert.Equal("mesh", ranges_Box[0]!["kind"]!.GetValue<string>());
            Assert.Equal("lines", ranges_Box[1]!["kind"]!.GetValue<string>());
            Assert.Equal(24, ranges_Box[1]!["vertexCount"]!.GetValue<int>());

            // Batches: opaque triangles, then the two line thicknesses, then the points.
            JsonArray nodes = jsonObject["nodes"]!.AsArray();
            Assert.Equal(4, nodes.Count);
            Assert.Equal("mesh", nodes[0]!["extras"]!["kind"]!.GetValue<string>());
            Assert.Equal("lines", nodes[1]!["extras"]!["kind"]!.GetValue<string>());
            Assert.Equal(6, nodes[1]!["extras"]!["thickness"]!.GetValue<double>());
            Assert.Equal("lines", nodes[2]!["extras"]!["kind"]!.GetValue<string>());
            Assert.Equal(3, nodes[2]!["extras"]!["thickness"]!.GetValue<double>());
            Assert.Equal("points", nodes[3]!["extras"]!["kind"]!.GetValue<string>());
            Assert.Equal(10, nodes[3]!["extras"]!["size"]!.GetValue<double>());

            string? pathReports = Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly());
            Assert.False(string.IsNullOrWhiteSpace(pathReports));

            File.WriteAllBytes(System.IO.Path.Combine(pathReports!, "GLTFViewer_LinesPointsMesh.glb"), glb!);

            string? path_Mixed = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "View3D_Mixed.json");
            Assert.False(string.IsNullOrWhiteSpace(path_Mixed));

            Classes.GLTFScene? gLTFScene_Mixed = GLTF.Create.GLTFScene([JsonNode.Parse(File.ReadAllText(path_Mixed!))], "View3D_Mixed", out _);
            Assert.NotNull(gLTFScene_Mixed);

            byte[]? glb_Mixed = gLTFScene_Mixed!.ToSystem_Bytes(true);
            Assert.NotNull(glb_Mixed);

            File.WriteAllBytes(System.IO.Path.Combine(pathReports!, "View3D_Mixed.glb"), glb_Mixed!);
        }
    }
}
