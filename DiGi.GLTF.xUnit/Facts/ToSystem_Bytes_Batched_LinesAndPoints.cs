using DiGi.Core.Classes;
using DiGi.Geometry.Spatial.Classes;
using SharpGLTF.Schema2;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace DiGi.GLTF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the batched payload of line and point sets (DiGi.GLTF#2).
        /// <para>A lines-only node and a points-only node give one LINES and one POINTS primitive with 2 × segment-count and n vertices, the set colours in COLOR_0, the entry index in _OBJECTID, the pixel sizes in the node and primitive extras, and one range per entry in objectMap. SharpGLTF must accept the payload.</para>
        /// </summary>
        [Fact]
        public void ToSystem_Bytes_Batched_LinesAndPoints()
        {
            Classes.GLTFLineSet gLTFLineSet = new(
                [new Segment3D(new Point3D(0, 0, 0), new Point3D(1, 0, 0)), new Segment3D(new Point3D(1, 0, 0), new Point3D(1, 1, 0)), new Segment3D(new Point3D(1, 1, 0), new Point3D(0, 1, 0))],
                new Color(byte.MaxValue, byte.MaxValue, 0, 0),
                1,
                2);

            Classes.GLTFPointSet gLTFPointSet = new(
                [new Point3D(0, 0, 1), new Point3D(1, 0, 1), new Point3D(1, 1, 1), new Point3D(0, 1, 1)],
                new Color(byte.MaxValue, 0, 0, byte.MaxValue),
                1,
                6);

            Classes.GLTFNode gLTFNode_Lines = new(
                "Lines",
                "0:/0",
                null,
                null,
                1,
                null,
                [gLTFLineSet],
                null);

            Classes.GLTFNode gLTFNode_Points = new(
                "Points",
                "0:/1",
                null,
                null,
                1,
                null,
                null,
                [gLTFPointSet]);

            Classes.GLTFScene? gLTFScene = new List<Classes.GLTFNode> { gLTFNode_Lines, gLTFNode_Points }.GLTFScene("sets");
            Assert.NotNull(gLTFScene);

            byte[]? glb = gLTFScene!.ToSystem_Bytes(true);
            Assert.NotNull(glb);

            ModelRoot modelRoot = ModelRoot.ParseGLB(new ArraySegment<byte>(glb!));
            Assert.Equal(2, modelRoot.LogicalMeshes.Count);

            MeshPrimitive meshPrimitive_Lines = modelRoot.LogicalMeshes[0].Primitives[0];
            Assert.Equal(PrimitiveType.LINES, meshPrimitive_Lines.DrawPrimitiveType);
            Assert.Equal(6, meshPrimitive_Lines.GetVertexAccessor("POSITION").Count);

            foreach (Vector4 vector4 in meshPrimitive_Lines.GetVertexAccessor("COLOR_0").AsColorArray())
            {
                Assert.Equal(new Vector4(1, 0, 0, 1), vector4);
            }

            foreach (float objectId in meshPrimitive_Lines.GetVertexAccessor("_OBJECTID").AsScalarArray())
            {
                Assert.Equal(0, objectId);
            }

            MeshPrimitive meshPrimitive_Points = modelRoot.LogicalMeshes[1].Primitives[0];
            Assert.Equal(PrimitiveType.POINTS, meshPrimitive_Points.DrawPrimitiveType);
            Assert.Equal(4, meshPrimitive_Points.GetVertexAccessor("POSITION").Count);

            foreach (Vector4 vector4 in meshPrimitive_Points.GetVertexAccessor("COLOR_0").AsColorArray())
            {
                Assert.Equal(new Vector4(0, 0, 1, 1), vector4);
            }

            foreach (float objectId in meshPrimitive_Points.GetVertexAccessor("_OBJECTID").AsScalarArray())
            {
                Assert.Equal(1, objectId);
            }

            JsonObject jsonObject = ToSystem_Bytes_Batched_LinesAndPoints_Json(glb!);

            JsonArray nodes = jsonObject["nodes"]!.AsArray();
            Assert.Equal("lines", nodes[0]!["extras"]!["kind"]!.GetValue<string>());
            Assert.Equal(2, nodes[0]!["extras"]!["thickness"]!.GetValue<double>());
            Assert.Equal("points", nodes[1]!["extras"]!["kind"]!.GetValue<string>());
            Assert.Equal(6, nodes[1]!["extras"]!["size"]!.GetValue<double>());

            JsonArray meshes = jsonObject["meshes"]!.AsArray();
            Assert.Equal(2, meshes[0]!["primitives"]![0]!["extras"]!["thickness"]!.GetValue<double>());
            Assert.Null(meshes[1]!["primitives"]![0]!["indices"]);

            JsonArray objectMap = jsonObject["scenes"]![0]!["extras"]!["objectMap"]!.AsArray();
            Assert.Equal(2, objectMap.Count);

            JsonObject range_Lines = Assert.Single(objectMap[0]!["ranges"]!.AsArray())!.AsObject();
            Assert.Equal("lines", range_Lines["kind"]!.GetValue<string>());
            Assert.Equal(0, range_Lines["batchIndex"]!.GetValue<int>());
            Assert.Equal(6, range_Lines["vertexCount"]!.GetValue<int>());
            Assert.Equal(6, range_Lines["indexCount"]!.GetValue<int>());
            Assert.Equal(0, objectMap[0]!["batchIndex"]!.GetValue<int>());

            JsonObject range_Points = Assert.Single(objectMap[1]!["ranges"]!.AsArray())!.AsObject();
            Assert.Equal("points", range_Points["kind"]!.GetValue<string>());
            Assert.Equal(1, range_Points["batchIndex"]!.GetValue<int>());
            Assert.Equal(4, range_Points["vertexCount"]!.GetValue<int>());
            Assert.Equal(0, range_Points["indexCount"]!.GetValue<int>());
        }

        /// <summary>
        /// Tests that line sets with different thicknesses go into separate LINES primitives whose extras carry the matching thickness, and that one node with a mesh, two line sets and a point set gives one objectMap entry with four ranges whose _OBJECTID values are the entry index.
        /// </summary>
        [Fact]
        public void ToSystem_Bytes_Batched_LinesAndPoints_Ranges()
        {
            Mesh3D mesh3D = new(
                [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(0, 1, 0), new Point3D(0, 0, 1)],
                [new int[] { 0, 2, 1 }, new int[] { 0, 1, 3 }, new int[] { 1, 2, 3 }, new int[] { 0, 3, 2 }]);

            Classes.GLTFNode gLTFNode_Other = new("Other", "other", mesh3D, null, 1, null);

            Classes.GLTFNode gLTFNode = new(
                "Mixed",
                "mixed",
                mesh3D,
                new Color(byte.MaxValue, 200, 200, 200),
                1,
                null,
                [
                    new Classes.GLTFLineSet([new Segment3D(new Point3D(0, 0, 0), new Point3D(1, 0, 0))], null, 1, 1),
                    new Classes.GLTFLineSet([new Segment3D(new Point3D(0, 0, 0), new Point3D(0, 1, 0)), new Segment3D(new Point3D(0, 1, 0), new Point3D(0, 1, 1))], null, 1, 4)
                ],
                [new Classes.GLTFPointSet([new Point3D(0, 0, 1)], null, 1, double.NaN)]);

            Classes.GLTFScene? gLTFScene = new List<Classes.GLTFNode> { gLTFNode_Other, gLTFNode }.GLTFScene("mixed");
            Assert.NotNull(gLTFScene);

            byte[]? glb = gLTFScene!.ToSystem_Bytes(true);
            Assert.NotNull(glb);

            ModelRoot modelRoot = ModelRoot.ParseGLB(new ArraySegment<byte>(glb!));

            // Triangles first (batch 0), then one LINES batch per thickness, then the POINTS batch.
            Assert.Equal(4, modelRoot.LogicalMeshes.Count);
            Assert.Equal(PrimitiveType.TRIANGLES, modelRoot.LogicalMeshes[0].Primitives[0].DrawPrimitiveType);
            Assert.Equal(PrimitiveType.LINES, modelRoot.LogicalMeshes[1].Primitives[0].DrawPrimitiveType);
            Assert.Equal(PrimitiveType.LINES, modelRoot.LogicalMeshes[2].Primitives[0].DrawPrimitiveType);
            Assert.Equal(PrimitiveType.POINTS, modelRoot.LogicalMeshes[3].Primitives[0].DrawPrimitiveType);

            JsonObject jsonObject = ToSystem_Bytes_Batched_LinesAndPoints_Json(glb!);

            JsonArray nodes = jsonObject["nodes"]!.AsArray();
            Assert.Equal(1, nodes[1]!["extras"]!["thickness"]!.GetValue<double>());
            Assert.Equal(4, nodes[2]!["extras"]!["thickness"]!.GetValue<double>());
            Assert.Null(nodes[3]!["extras"]!["size"]);

            JsonArray objectMap = jsonObject["scenes"]![0]!["extras"]!["objectMap"]!.AsArray();
            Assert.Equal(2, objectMap.Count);
            Assert.Equal("mixed", objectMap[1]!["reference"]!.GetValue<string>());

            JsonArray ranges = objectMap[1]!["ranges"]!.AsArray();
            Assert.Equal(4, ranges.Count);
            Assert.Equal(["mesh", "lines", "lines", "points"], [ranges[0]!["kind"]!.GetValue<string>(), ranges[1]!["kind"]!.GetValue<string>(), ranges[2]!["kind"]!.GetValue<string>(), ranges[3]!["kind"]!.GetValue<string>()]);

            // The legacy single-range fields describe the first range.
            Assert.Equal(ranges[0]!["batchIndex"]!.GetValue<int>(), objectMap[1]!["batchIndex"]!.GetValue<int>());
            Assert.Equal(ranges[0]!["vertexStart"]!.GetValue<int>(), objectMap[1]!["vertexStart"]!.GetValue<int>());

            foreach (JsonNode? range in ranges)
            {
                int batchIndex = range!["batchIndex"]!.GetValue<int>();
                int vertexStart = range["vertexStart"]!.GetValue<int>();
                int vertexCount = range["vertexCount"]!.GetValue<int>();
                Assert.True(vertexCount > 0);

                IList<float> objectIds = modelRoot.LogicalMeshes[batchIndex].Primitives[0].GetVertexAccessor("_OBJECTID").AsScalarArray();
                for (int i = vertexStart; i < vertexStart + vertexCount; i++)
                {
                    Assert.Equal(1, objectIds[i]);
                }
            }
        }

        /// <summary>
        /// Tests that a mesh-only scene keeps the payload structure from before line and point sets: triangle batches 0 (opaque) and 1 (blended), mode 4, indices present, no extensions, and one mesh range per objectMap entry matching its legacy fields.
        /// </summary>
        [Fact]
        public void ToSystem_Bytes_Batched_MeshOnlyUnchanged()
        {
            Mesh3D mesh3D = new(
                [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(0, 1, 0), new Point3D(0, 0, 1)],
                [new int[] { 0, 2, 1 }, new int[] { 0, 1, 3 }, new int[] { 1, 2, 3 }, new int[] { 0, 3, 2 }]);

            Classes.GLTFNode gLTFNode_Opaque = new("Opaque", "opaque", mesh3D, null, 1, null);
            Classes.GLTFNode gLTFNode_Blended = new("Blended", "blended", mesh3D, null, 0.5, null);

            Classes.GLTFScene? gLTFScene = new List<Classes.GLTFNode> { gLTFNode_Opaque, gLTFNode_Blended }.GLTFScene("mesh");
            Assert.NotNull(gLTFScene);

            byte[]? glb = gLTFScene!.ToSystem_Bytes(true);
            Assert.NotNull(glb);

            ModelRoot modelRoot = ModelRoot.ParseGLB(new ArraySegment<byte>(glb!));
            Assert.Equal(2, modelRoot.LogicalMeshes.Count);
            foreach (Mesh mesh in modelRoot.LogicalMeshes)
            {
                MeshPrimitive meshPrimitive = Assert.Single(mesh.Primitives);
                Assert.Equal(PrimitiveType.TRIANGLES, meshPrimitive.DrawPrimitiveType);
                Assert.Equal(12, meshPrimitive.GetIndices().Count);
            }

            JsonObject jsonObject = ToSystem_Bytes_Batched_LinesAndPoints_Json(glb!);
            Assert.Null(jsonObject["extensionsUsed"]);
            Assert.Equal(8, jsonObject["accessors"]!.AsArray().Count);
            Assert.Equal(8, jsonObject["bufferViews"]!.AsArray().Count);

            JsonArray objectMap = jsonObject["scenes"]![0]!["extras"]!["objectMap"]!.AsArray();
            Assert.Equal(2, objectMap.Count);
            for (int i = 0; i < objectMap.Count; i++)
            {
                JsonObject entry = objectMap[i]!.AsObject();
                Assert.Equal(i, entry["batchIndex"]!.GetValue<int>());

                JsonObject range = Assert.Single(entry["ranges"]!.AsArray())!.AsObject();
                Assert.Equal("mesh", range["kind"]!.GetValue<string>());
                foreach (string name in new string[] { "batchIndex", "vertexStart", "vertexCount", "indexStart", "indexCount" })
                {
                    Assert.Equal(entry[name]!.GetValue<int>(), range[name]!.GetValue<int>());
                }
            }
        }

        /// <summary>
        /// Tests that <see cref="Create.GLTFScene(IEnumerable{Classes.GLTFNode}?, string?, IEnumerable{Classes.GLTFLight}?, Classes.GLTFCamera?, Point3D?)"/> shifts line and point vertices by the reference point like mesh vertices, and that a scene with only lines and points still gets a reference point.
        /// </summary>
        [Fact]
        public void GLTFScene_LineSetsShifted()
        {
            Segment3D segment3D = new(new Point3D(500000, 6000000, 100), new Point3D(500010, 6000020, 110));
            Point3D point3D = new(500005, 6000010, 105);

            Classes.GLTFNode gLTFNode = new(
                "World",
                "world",
                null,
                null,
                1,
                null,
                [new Classes.GLTFLineSet([segment3D], null, 1, double.NaN)],
                [new Classes.GLTFPointSet([point3D], null, 1, double.NaN)]);

            Classes.GLTFScene? gLTFScene = new List<Classes.GLTFNode> { gLTFNode }.GLTFScene("world");
            Assert.NotNull(gLTFScene);

            Point3D? referencePoint = gLTFScene!.ReferencePoint;
            Assert.NotNull(referencePoint);
            Assert.Equal(500005, referencePoint!.X, 6);
            Assert.Equal(6000010, referencePoint.Y, 6);
            Assert.Equal(100, referencePoint.Z, 6);

            Classes.GLTFNode gLTFNode_Local = Assert.Single(gLTFScene.Nodes!);

            Segment3D segment3D_Local = Assert.Single(Assert.Single(gLTFNode_Local.LineSets!).Segment3Ds!);
            Assert.Equal(segment3D.Start!.X - referencePoint.X, segment3D_Local.Start!.X, 6);
            Assert.Equal(segment3D.Start.Y - referencePoint.Y, segment3D_Local.Start.Y, 6);
            Assert.Equal(segment3D.End!.Z - referencePoint.Z, segment3D_Local.End!.Z, 6);

            Point3D point3D_Local = Assert.Single(Assert.Single(gLTFNode_Local.PointSets!).Point3Ds!);
            Assert.Equal(0, point3D_Local.X, 6);
            Assert.Equal(0, point3D_Local.Y, 6);
            Assert.Equal(5, point3D_Local.Z, 6);
        }

        private static JsonObject ToSystem_Bytes_Batched_LinesAndPoints_Json(byte[] glb)
        {
            // GLB: 12-byte header, then the JSON chunk [length, type, data].
            int length = BitConverter.ToInt32(glb, 12);
            string json = Encoding.UTF8.GetString(glb, 20, length);

            return JsonNode.Parse(json)!.AsObject();
        }
    }
}
