using DiGi.Core.Classes;
using DiGi.Geometry.Spatial.Classes;
using DiGi.Geometry.Spatial.Interfaces;
using System.Collections.Generic;

namespace DiGi.GLTF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests Classes.GLTFLineSet
        /// </summary>
        [Fact]
        public void GLTFLineSet()
        {
            List<Segment3D> segment3Ds = [new Segment3D(new Point3D(0, 0, 0), new Point3D(1, 0, 0)), new Segment3D(new Point3D(1, 0, 0), new Point3D(1, 1, 0))];
            Color color = new(255, 255, 0, 0);
            Classes.GLTFLineSet set = new(segment3Ds, color, 0.5, 3);
            Assert.NotNull(set.Segment3Ds);
            Assert.Equal(2, set.Segment3Ds.Count);
            Assert.NotNull(set.Color);
            Assert.Equal(255, set.Color.Red);
            Assert.Equal(0.5, set.Opacity);
            Assert.Equal(3, set.Thickness);
            Core.xUnit.Query.SerializationCheck(set);

            Classes.GLTFLineSet copy = new(set);
            Assert.NotNull(copy.Segment3Ds);
            Assert.Equal(set.Segment3Ds.Count, copy.Segment3Ds.Count);
            for (int i = 0; i < set.Segment3Ds.Count; i++)
            {
                Assert.Equal(set.Segment3Ds[i].Start!.X, copy.Segment3Ds[i].Start!.X);
                Assert.Equal(set.Segment3Ds[i].End!.X, copy.Segment3Ds[i].End!.X);
            }
            Assert.NotNull(copy.Color);
            Assert.Equal(set.Color.Red, copy.Color.Red);
            Assert.Equal(set.Opacity, copy.Opacity);
            Assert.Equal(set.Thickness, copy.Thickness);

            Classes.GLTFLineSet x = new(null, null, 1, double.NaN);
            Assert.Null(x.Segment3Ds);
            Assert.Null(x.Color);
            Assert.True(double.IsNaN(x.Thickness));
            Core.xUnit.Query.SerializationCheck(x);
        }

        /// <summary>
        /// Tests Classes.GLTFPointSet
        /// </summary>
        [Fact]
        public void GLTFPointSet()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(0, 1, 0)];
            Color color = new(255, 0, 255, 0);
            Classes.GLTFPointSet set = new(point3Ds, color, 0.25, 8);
            Assert.NotNull(set.Point3Ds);
            Assert.Equal(3, set.Point3Ds.Count);
            Assert.NotNull(set.Color);
            Assert.Equal(255, set.Color.Green);
            Assert.Equal(0.25, set.Opacity);
            Assert.Equal(8, set.Size);
            Core.xUnit.Query.SerializationCheck(set);

            Classes.GLTFPointSet copy = new(set);
            Assert.NotNull(copy.Point3Ds);
            Assert.Equal(set.Point3Ds.Count, copy.Point3Ds.Count);
            for (int i = 0; i < set.Point3Ds.Count; i++)
            {
                Assert.Equal(set.Point3Ds[i].X, copy.Point3Ds[i].X);
            }
            Assert.NotNull(copy.Color);
            Assert.Equal(set.Color.Green, copy.Color.Green);
            Assert.Equal(set.Opacity, copy.Opacity);
            Assert.Equal(set.Size, copy.Size);

            Classes.GLTFPointSet x = new(null, null, 1, double.NaN);
            Assert.Null(x.Point3Ds);
            Assert.Null(x.Color);
            Assert.True(double.IsNaN(x.Size));
            Core.xUnit.Query.SerializationCheck(x);
        }

        /// <summary>
        /// Tests Classes.GLTFNode with line sets and point sets
        /// </summary>
        [Fact]
        public void GLTFNode_Sets()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(0, 1, 0), new Point3D(0, 0, 1)];
            List<int[]> triangles = [new int[] { 0, 2, 1 }, new int[] { 0, 1, 3 }, new int[] { 1, 2, 3 }, new int[] { 0, 3, 2 }];
            Mesh3D mesh3D = new(point3Ds, triangles);

            List<Segment3D> segment3Ds = [new Segment3D(new Point3D(0, 0, 0), new Point3D(1, 0, 0)), new Segment3D(new Point3D(1, 0, 0), new Point3D(1, 1, 0))];
            Classes.GLTFLineSet lineSet1 = new(segment3Ds, new Color(255, 255, 0, 0), 0.5, 3);
            Classes.GLTFLineSet lineSet2 = new(segment3Ds, new Color(255, 0, 255, 0), 1, 1);
            Classes.GLTFPointSet pointSet = new([new Point3D(0, 0, 0)], new Color(255, 0, 0, 255), 1, 8);

            Classes.GLTFNode node = new(
                "name",
                "reference",
                mesh3D,
                new Color(255, 255, 255, 255),
                1,
                "properties",
                [lineSet1, lineSet2],
                [pointSet]);
            Assert.NotNull(node.LineSets);
            Assert.Equal(2, node.LineSets.Count);
            Assert.NotNull(node.PointSets);
            Assert.Single(node.PointSets);
            Assert.Equal("name", node.Name);
            Assert.Equal("reference", node.Reference);
            Assert.Equal("properties", node.Properties);
            Assert.NotNull(node.Mesh3D);
            Core.xUnit.Query.SerializationCheck(node);

            Classes.GLTFNode copy = new(node);
            Assert.NotNull(copy.LineSets);
            Assert.NotNull(copy.PointSets);
            Assert.Equal(node.LineSets.Count, copy.LineSets.Count);
            Assert.Equal(node.PointSets.Count, copy.PointSets.Count);
            Assert.Equal(node.LineSets[0].Thickness, copy.LineSets[0].Thickness);
            Assert.Equal(node.PointSets[0].Size, copy.PointSets[0].Size);

            Classes.GLTFNode nodeWithoutSets = new("name", null, null, null, 1, null);
            Assert.Null(nodeWithoutSets.LineSets);
            Assert.Null(nodeWithoutSets.PointSets);
            Core.xUnit.Query.SerializationCheck(nodeWithoutSets);

            Classes.GLTFNode linesOnly = new(
                "name",
                null,
                null,
                null,
                1,
                null,
                [lineSet1],
                null);
            Assert.Null(linesOnly.Mesh3D);
            Assert.NotNull(linesOnly.LineSets);
            Assert.Single(linesOnly.LineSets);
            Core.xUnit.Query.SerializationCheck(linesOnly);
        }

        /// <summary>
        /// Tests Classes.GLTFConversionSummary
        /// </summary>
        [Fact]
        public void GLTFConversionSummary()
        {
            Dictionary<string, int> drawn = new() { { "Polygon3D", 2 }, { "Point3D", 1 } };
            Dictionary<string, int> notDrawn = new() { { "Line3D", 1 } };
            Classes.GLTFConversionSummary summary = new(drawn, notDrawn, 3);
            Assert.NotNull(summary.Drawn);
            Assert.NotNull(summary.NotDrawn);
            Assert.Equal(2, summary.Drawn["Polygon3D"]);
            Assert.Equal(1, summary.Drawn["Point3D"]);
            Assert.Equal(1, summary.NotDrawn["Line3D"]);
            Assert.Equal(3, summary.Hidden);
            Core.xUnit.Query.SerializationCheck(summary);

            Classes.GLTFConversionSummary copy = new(summary);
            Assert.NotNull(copy.Drawn);
            Assert.NotNull(copy.NotDrawn);
            Assert.Equal(summary.Drawn.Count, copy.Drawn.Count);
            Assert.Equal(summary.Drawn["Polygon3D"], copy.Drawn["Polygon3D"]);
            Assert.Equal(summary.Drawn["Point3D"], copy.Drawn["Point3D"]);
            Assert.Equal(summary.NotDrawn["Line3D"], copy.NotDrawn["Line3D"]);
            Assert.Equal(summary.Hidden, copy.Hidden);
        }

        /// <summary>
        /// Tests GLTF.Create.GLTFLineSet and GLTF.Create.GLTFPointSet
        /// </summary>
        [Fact]
        public void Create_GLTFLineSet()
        {
            Segment3D segment3D = new(new Point3D(0, 0, 0), new Point3D(1, 0, 0));
            List<ISegmentable3D> segmentable3Ds = [segment3D];
            Classes.GLTFLineSet? set = GLTF.Create.GLTFLineSet(segmentable3Ds, null, 1, double.NaN);
            Assert.NotNull(set);
            Assert.NotNull(set.Segment3Ds);
            Assert.Single(set.Segment3Ds);

            Polyline3D polyline3D = new([new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(1, 1, 0), new Point3D(0, 1, 0)]);
            List<ISegmentable3D> segmentable3Ds2 = [polyline3D];
            Classes.GLTFLineSet? set2 = GLTF.Create.GLTFLineSet(segmentable3Ds2, null, 1, double.NaN);
            Assert.NotNull(set2);
            Assert.NotNull(set2.Segment3Ds);
            Assert.Equal(3, set2.Segment3Ds.Count);

            Polygon3D? polygon3D = DiGi.Geometry.Spatial.Create.Polygon3D([new Point3D(0, 0, 0), new Point3D(10, 0, 0), new Point3D(10, 10, 0), new Point3D(0, 10, 0)]);
            Assert.NotNull(polygon3D);
            List<ISegmentable3D> segmentable3Ds3 = [polygon3D!];
            Classes.GLTFLineSet? set3 = GLTF.Create.GLTFLineSet(segmentable3Ds3, null, 1, double.NaN);
            Assert.NotNull(set3);
            Assert.NotNull(set3.Segment3Ds);
            Assert.Equal(4, set3.Segment3Ds.Count);

            Assert.Null(GLTF.Create.GLTFLineSet(null, null, 1, double.NaN));
            Assert.Null(GLTF.Create.GLTFLineSet(new List<ISegmentable3D>(), null, 1, double.NaN));

            Assert.Null(GLTF.Create.GLTFPointSet(null, null, 1, double.NaN));
            Assert.Null(GLTF.Create.GLTFPointSet(new List<Point3D>(), null, 1, double.NaN));
        }
    }
}
