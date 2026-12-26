using DiGi.GIS.Classes;
using DiGi.Geometry.Spatial.Classes;
using System.Collections.Generic;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that only the exact set of surfaces the server's model has counts: both references once in any order, with possible values and facing where the model says, within the tolerance of a coordinate of a normal.
        /// </summary>
        [Fact]
        public void IsNodeSolarSurfaceSetValid()
        {
            Dictionary<string, Vector3D> normals = new() { ["A"] = new Vector3D(0, 0, 1), ["B"] = new Vector3D(0, 0, 1) };

            Assert.True(Query.IsNodeSolarSurfaceSetValid([SolarSurface("A"), SolarSurface("B")], normals));
            Assert.True(Query.IsNodeSolarSurfaceSetValid([SolarSurface("B"), SolarSurface("A")], normals));

            Assert.False(Query.IsNodeSolarSurfaceSetValid(null, normals));
            Assert.False(Query.IsNodeSolarSurfaceSetValid([], normals));
            Assert.False(Query.IsNodeSolarSurfaceSetValid([SolarSurface("A"), SolarSurface("B")], null));
            Assert.False(Query.IsNodeSolarSurfaceSetValid([], new Dictionary<string, Vector3D>()));

            Assert.False(Query.IsNodeSolarSurfaceSetValid([SolarSurface("A")], normals));
            Assert.False(Query.IsNodeSolarSurfaceSetValid([SolarSurface("A"), SolarSurface("B"), SolarSurface("C")], normals));
            Assert.False(Query.IsNodeSolarSurfaceSetValid([SolarSurface("A"), SolarSurface("C")], normals));
            Assert.False(Query.IsNodeSolarSurfaceSetValid([SolarSurface("A"), SolarSurface("A")], normals));

            Assert.False(Query.IsNodeSolarSurfaceSetValid([SolarSurface("A", skyVisibility: 2), SolarSurface("B")], normals));

            Assert.True(Query.IsNodeSolarSurfaceSetValid([new SurfaceSolarRadiation("A", 10, new Vector3D(5e-7, 0, 1), 0.5, 0.5, 100, 100, 0, 0, 100, 1000, SolarSurface("A").ShadingFactors), SolarSurface("B")], normals));
            Assert.False(Query.IsNodeSolarSurfaceSetValid([new SurfaceSolarRadiation("A", 10, new Vector3D(2e-6, 0, 1), 0.5, 0.5, 100, 100, 0, 0, 100, 1000, SolarSurface("A").ShadingFactors), SolarSurface("B")], normals));
            Assert.False(Query.IsNodeSolarSurfaceSetValid([new SurfaceSolarRadiation("A", 10, new Vector3D(0, 0, -1), 0.5, 0.5, 100, 100, 0, 0, 100, 1000, SolarSurface("A").ShadingFactors), SolarSurface("B")], normals));
        }
    }
}