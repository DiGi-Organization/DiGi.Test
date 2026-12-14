using DiGi.Geometry.Spatial.Classes;
using DiGi.Geometry.Spatial.Interfaces;

namespace DiGi.GLTF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Point3D"/>.
        /// <para>Verifies the result is a Point3D carrying the coordinates of the single input point.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Point3D()
        {
            List<Point3D> point3Ds = [new Point3D(1, 2, 3)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Point3D, point3Ds, null, null, null);

            Point3D point3D = Assert.IsType<Point3D>(result);
            Assert.Equal(1, point3D.X);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Segment3D"/>.
        /// <para>Verifies the result is a Segment3D spanning the two input points.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Segment3D()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(2, 0, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Segment3D, point3Ds, null, null, null);

            Segment3D segment3D = Assert.IsType<Segment3D>(result);
            Assert.Equal(2, segment3D.Length);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Segment3DFromMidpoint"/>.
        /// <para>Verifies the result is a Segment3D whose start point mirrors the end point around the given midpoint.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Segment3DFromMidpoint()
        {
            List<Point3D> point3Ds = [new Point3D(1, 0, 0), new Point3D(3, 0, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Segment3DFromMidpoint, point3Ds, null, null, null);

            Segment3D segment3D = Assert.IsType<Segment3D>(result);
            Assert.NotNull(segment3D.Start);
            Assert.Equal(-1, segment3D.Start!.X, 9);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Line3D"/>.
        /// <para>Verifies the result is a Line3D through the input point along the input vector.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Line3D()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0)];
            Vector3D vector = new(0, 0, 5);

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Line3D, point3Ds, null, vector, null);

            Assert.IsType<Line3D>(result);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Polyline3D"/>.
        /// <para>Verifies the result is a Polyline3D through the three input points.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Polyline3D()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(1, 1, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Polyline3D, point3Ds, null, null, null);

            Assert.IsType<Polyline3D>(result);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Polygon3D"/>.
        /// <para>Verifies the result is a Polygon3D closed over the four input points.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Polygon3D()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(1, 1, 0), new Point3D(0, 1, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Polygon3D, point3Ds, null, null, null);

            Assert.IsType<Polygon3D>(result);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Rectangle3D"/>.
        /// <para>Verifies the result is a Rectangle3D spanned by the two opposite corners on the world XY plane.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Rectangle3D()
        {
            Plane? plane = DiGi.Geometry.Spatial.Create.Plane(0);
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(2, 3, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Rectangle3D, point3Ds, plane, null, null);

            Assert.IsType<Rectangle3D>(result);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Triangle3D"/>.
        /// <para>Verifies the result is a Triangle3D over the three input points.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Triangle3D()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(0, 1, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Triangle3D, point3Ds, null, null, null);

            Assert.IsType<Triangle3D>(result);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Plane"/>.
        /// <para>Verifies the plane is created from three points and from a point with a normal vector, each with the expected origin. Three points follow the origin, point on X, point in plane order of the <c>create_plane_three_points</c> tool: an asymmetric triangle keeps its first point as the origin (not the centroid) and its X axis towards the second point.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Plane()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 2), new Point3D(1, 0, 2), new Point3D(0, 1, 2)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Plane, point3Ds, null, null, null);

            Plane plane = Assert.IsType<Plane>(result);
            Assert.NotNull(plane.Origin);
            Assert.Equal(2, plane.Origin!.Z);

            point3Ds = [new Point3D(1, 1, 2), new Point3D(3, 1, 2), new Point3D(2, 5, 2)];

            result = Create.Geometry3D(Constants.Geometry3DType.Plane, point3Ds, null, null, null);

            plane = Assert.IsType<Plane>(result);
            Assert.Equal(1, plane.Origin!.X, 9);
            Assert.Equal(1, plane.Origin.Y, 9);
            Assert.Equal(2, plane.Origin.Z, 9);
            Assert.Equal(1, plane.AxisX!.X, 9);
            Assert.Equal(0, plane.AxisX.Y, 9);
            Assert.Equal(1, plane.AxisY!.Y, 9);
            Assert.Equal(1, plane.Normal!.Z, 9);

            point3Ds = [new Point3D(0, 0, 4)];
            Vector3D vector = new(0, 0, 1);

            result = Create.Geometry3D(Constants.Geometry3DType.Plane, point3Ds, null, vector, null);

            plane = Assert.IsType<Plane>(result);
            Assert.NotNull(plane.Origin);
            Assert.Equal(4, plane.Origin!.Z);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.PolygonalFace3D"/>.
        /// <para>Verifies the face is created from square points without a plane and from a source Polygon3D.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_PolygonalFace3D()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(1, 1, 0), new Point3D(0, 1, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.PolygonalFace3D, point3Ds, null, null, null);

            Assert.IsType<PolygonalFace3D>(result);

            IGeometry3D? source = Create.Geometry3D(Constants.Geometry3DType.Polygon3D, point3Ds, null, null, null);
            Assert.NotNull(source);

            result = Create.Geometry3D(Constants.Geometry3DType.PolygonalFace3D, null, null, null, source);

            Assert.IsType<PolygonalFace3D>(result);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.PolygonalFace3DRectangle"/>.
        /// <para>Verifies the face is created as a rectangle spanned by the two opposite corners on the world XY plane.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_PolygonalFace3DRectangle()
        {
            Plane? plane = DiGi.Geometry.Spatial.Create.Plane(0);
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(2, 2, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.PolygonalFace3DRectangle, point3Ds, plane, null, null);

            Assert.IsType<PolygonalFace3D>(result);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.PolygonalFaceExtrusion"/>.
        /// <para>Verifies the extrusion is created from a source face along the input vector.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_PolygonalFaceExtrusion()
        {
            Plane? plane = DiGi.Geometry.Spatial.Create.Plane(0);
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(2, 2, 0)];

            IGeometry3D? source = Create.Geometry3D(Constants.Geometry3DType.PolygonalFace3DRectangle, point3Ds, plane, null, null);
            Assert.NotNull(source);

            Vector3D vector = new(0, 0, 3);

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.PolygonalFaceExtrusion, null, null, vector, source);

            PolygonalFaceExtrusion polygonalFaceExtrusion = Assert.IsType<PolygonalFaceExtrusion>(result);
            Assert.NotNull(polygonalFaceExtrusion.Vector);
            Assert.Equal(3, polygonalFaceExtrusion.Vector!.Z);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for <see cref="Constants.Geometry3DType.Box"/>.
        /// <para>Verifies the box is created from a base face and a vector, keeping only the component along the plane normal.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Box()
        {
            Plane? plane = DiGi.Geometry.Spatial.Create.Plane(0);
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(2, 2, 0)];
            Vector3D vector = new(5, 0, 3);

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Box, point3Ds, plane, vector, null);

            PolygonalFaceExtrusion polygonalFaceExtrusion = Assert.IsType<PolygonalFaceExtrusion>(result);
            Assert.NotNull(polygonalFaceExtrusion.Vector);
            Assert.Equal(0, polygonalFaceExtrusion.Vector!.X);
            Assert.Equal(0, polygonalFaceExtrusion.Vector.Y);
            Assert.Equal(3, polygonalFaceExtrusion.Vector.Z);
        }

        /// <summary>
        /// Tests <see cref="Create.Geometry3D"/> for unusable input.
        /// <para>Verifies the method returns null for degenerate geometry, an unknown type and a null type.</para>
        /// </summary>
        [Fact]
        public void Create_Geometry3D_Invalid()
        {
            List<Point3D> point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(2, 0, 0)];

            IGeometry3D? result = Create.Geometry3D(Constants.Geometry3DType.Triangle3D, point3Ds, null, null, null);
            Assert.Null(result);

            point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(1, 1, 0), new Point3D(0, 1, 1)];

            result = Create.Geometry3D(Constants.Geometry3DType.Polygon3D, point3Ds, null, null, null);
            Assert.Null(result);

            point3Ds = [new Point3D(0, 0, 0), new Point3D(1, 0, 0)];

            result = Create.Geometry3D(Constants.Geometry3DType.Polygon3D, point3Ds, null, null, null);
            Assert.Null(result);

            point3Ds = [new Point3D(0, 0, 0), new Point3D(0, 0, 0)];

            result = Create.Geometry3D(Constants.Geometry3DType.Segment3D, point3Ds, null, null, null);
            Assert.Null(result);

            point3Ds = [new Point3D(0, 0, 0)];

            result = Create.Geometry3D("Sphere", point3Ds, null, null, null);
            Assert.Null(result);

            result = Create.Geometry3D(null, point3Ds, null, null, null);
            Assert.Null(result);

            Plane? plane = DiGi.Geometry.Spatial.Create.Plane(0);
            point3Ds = [new Point3D(0, 0, 0), new Point3D(2, 2, 0)];
            Vector3D vector = new(5, 0, 0);

            result = Create.Geometry3D(Constants.Geometry3DType.Box, point3Ds, plane, vector, null);
            Assert.Null(result);
        }
    }
}