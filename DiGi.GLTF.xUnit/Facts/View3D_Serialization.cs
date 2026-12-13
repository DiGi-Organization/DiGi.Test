using DiGi.Geometry.Spatial.Classes;
using System.Collections.Generic;

namespace DiGi.GLTF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the <see cref="Classes.View3DLighting"/> primary constructor, the JSON serialization round-trip and the copy-constructor clone path.
        /// </summary>
        [Fact]
        public void View3DLighting_Serialization()
        {
            Classes.View3DLighting view3DLighting = new(200, 30, 1.5, 0.4);
            Assert.Equal(200, view3DLighting.Azimuth);
            Assert.Equal(30, view3DLighting.Altitude);
            Assert.Equal(1.5, view3DLighting.Intensity);
            Assert.Equal(0.4, view3DLighting.AmbientIntensity);

            Core.xUnit.Query.SerializationCheck(view3DLighting);

            Classes.View3DLighting view3DLighting_Copy = new(view3DLighting);
            Assert.Equal(view3DLighting.Azimuth, view3DLighting_Copy.Azimuth);
            Assert.Equal(view3DLighting.Altitude, view3DLighting_Copy.Altitude);
            Assert.Equal(view3DLighting.Intensity, view3DLighting_Copy.Intensity);
            Assert.Equal(view3DLighting.AmbientIntensity, view3DLighting_Copy.AmbientIntensity);
        }

        /// <summary>
        /// Tests the <see cref="Classes.View3DSettings"/> primary constructor, the JSON serialization round-trip and the copy-constructor clone path.
        /// </summary>
        [Fact]
        public void View3DSettings_Serialization()
        {
            Classes.View3DSettings view3DSettings = new(
                false, false, false, false, false,
                0.3, 500, true, false, 0.5,
                ["End", "Mid"], true);
            Assert.Equal(0.3, view3DSettings.Fog);
            Assert.Equal(500, view3DSettings.ViewRange);
            Assert.True(view3DSettings.UnlitColors);
            Assert.False(view3DSettings.GridVisible);
            Assert.Equal(0.5, view3DSettings.GridSpacing);
            Assert.NotNull(view3DSettings.Snaps);
            Assert.Equal(2, view3DSettings.Snaps!.Count);
            Assert.Equal("End", view3DSettings.Snaps[0]);
            Assert.Equal("Mid", view3DSettings.Snaps[1]);
            Assert.True(view3DSettings.Ortho);

            Core.xUnit.Query.SerializationCheck(view3DSettings);

            Classes.View3DSettings view3DSettings_Copy = new(view3DSettings);
            Assert.Equal(view3DSettings.Fog, view3DSettings_Copy.Fog);
            Assert.Equal(view3DSettings.ViewRange, view3DSettings_Copy.ViewRange);
            Assert.Equal(view3DSettings.UnlitColors, view3DSettings_Copy.UnlitColors);
            Assert.Equal(view3DSettings.GridVisible, view3DSettings_Copy.GridVisible);
            Assert.Equal(view3DSettings.GridSpacing, view3DSettings_Copy.GridSpacing);
            Assert.NotNull(view3DSettings_Copy.Snaps);
            Assert.Equal(view3DSettings.Snaps!.Count, view3DSettings_Copy.Snaps!.Count);
            Assert.Equal(view3DSettings.Snaps[0], view3DSettings_Copy.Snaps![0]);
            Assert.Equal(view3DSettings.Snaps[1], view3DSettings_Copy.Snaps![1]);
            Assert.Equal(view3DSettings.Ortho, view3DSettings_Copy.Ortho);
        }

        /// <summary>
        /// Tests the <see cref="Classes.View3DObject"/> primary constructor, the JSON serialization round-trip and the copy-constructor clone path.
        /// </summary>
        [Fact]
        public void View3DObject_Serialization()
        {
            PolygonalFaceExtrusion polygonalFaceExtrusion = new(
                new PolygonalFace3D(new Rectangle3D(DiGi.Geometry.Spatial.Create.Plane(0), 2, 2)),
                new Vector3D(0, 0, 3));
            Dictionary<string, string> properties = new()
            {
                { "Owner", "Jakub" },
                { "Phase", "2" }
            };

            System.Guid guid = System.Guid.NewGuid();
            Classes.View3DObject view3DObject = new(guid, polygonalFaceExtrusion, "Box 1", "Walls", null, properties);
            Assert.Equal(guid, view3DObject.Guid);
            Assert.NotNull(view3DObject.Geometry);
            Assert.IsType<PolygonalFaceExtrusion>(view3DObject.Geometry);
            Assert.Equal("Box 1", view3DObject.Name);
            Assert.Equal("Walls", view3DObject.Layer);
            Assert.Null(view3DObject.Appearance);
            Assert.NotNull(view3DObject.Properties);
            Assert.Equal(2, view3DObject.Properties!.Count);
            Assert.Equal("Jakub", view3DObject.Properties["Owner"]);
            Assert.Equal("2", view3DObject.Properties["Phase"]);

            Core.xUnit.Query.SerializationCheck(view3DObject);

            Classes.View3DObject view3DObject_Copy = new(view3DObject);
            Assert.Equal(view3DObject.Guid, view3DObject_Copy.Guid);
            Assert.NotNull(view3DObject_Copy.Geometry);
            Assert.IsType<PolygonalFaceExtrusion>(view3DObject_Copy.Geometry);
            Assert.Equal(view3DObject.Name, view3DObject_Copy.Name);
            Assert.Equal(view3DObject.Layer, view3DObject_Copy.Layer);
            Assert.Null(view3DObject_Copy.Appearance);
            Assert.NotNull(view3DObject_Copy.Properties);
            Assert.Equal(view3DObject.Properties!.Count, view3DObject_Copy.Properties!.Count);
            Assert.Equal(view3DObject.Properties["Owner"], view3DObject_Copy.Properties!["Owner"]);
            Assert.Equal(view3DObject.Properties["Phase"], view3DObject_Copy.Properties!["Phase"]);
        }

        /// <summary>
        /// Tests the <see cref="Classes.View3D"/> primary constructor, the JSON serialization round-trip and the copy-constructor clone path.
        /// </summary>
        [Fact]
        public void View3D_Serialization()
        {
            Classes.GLTFCamera gLTFCamera = new("Camera 1", new Point3D(10, 10, 10), new Point3D(0, 0, 0), 60, false);
            Classes.View3DLighting view3DLighting = new(200, 30, 1.5, 0.4);
            Classes.View3DSettings view3DSettings = new(
                false, false, false, false, false,
                0.3, 500, true, false, 0.5,
                ["End", "Mid"], true);
            CoordinateSystem3D coordinateSystem3D = new(new Point3D(1, 2, 0), new Vector3D(1, 0, 0), new Vector3D(0, 1, 0));

            PolygonalFaceExtrusion polygonalFaceExtrusion = new(
                new PolygonalFace3D(new Rectangle3D(DiGi.Geometry.Spatial.Create.Plane(0), 2, 2)),
                new Vector3D(0, 0, 3));
            Classes.View3DObject view3DObject1 = new(System.Guid.NewGuid(), polygonalFaceExtrusion, "Box 1", "Walls", null, new Dictionary<string, string>
            {
                { "Owner", "Jakub" },
                { "Phase", "2" }
            });
            Classes.View3DObject view3DObject2 = new(System.Guid.NewGuid(), new Point3D(5, 5, 5), null, null, new DiGi.Geometry.Visual.Core.Classes.PointAppearance(new DiGi.Core.Classes.Color(byte.MaxValue, 200, 30, 30), 6), null);

            Classes.View3D view3D = new("View 1", gLTFCamera, view3DLighting, view3DSettings, coordinateSystem3D, DiGi.Geometry.Spatial.Create.Plane(3), [view3DObject1, view3DObject2]);
            Assert.Equal("View 1", view3D.Name);
            Assert.NotNull(view3D.Camera);
            Assert.Equal("Camera 1", view3D.Camera!.Name);
            Assert.Equal(60, view3D.Camera.FieldOfView);
            Assert.False(view3D.Camera.AutoFrame);
            Assert.Equal(10, view3D.Camera.Position!.X);
            Assert.NotNull(view3D.Lighting);
            Assert.Equal(200, view3D.Lighting!.Azimuth);
            Assert.NotNull(view3D.Settings);
            Assert.Equal(0.3, view3D.Settings!.Fog);
            Assert.NotNull(view3D.DocumentCoordinateSystem);
            Assert.NotNull(view3D.WorkPlane);
            Assert.Equal(3, view3D.WorkPlane!.Origin!.Z);
            Assert.NotNull(view3D.Objects);
            Assert.Equal(2, view3D.Objects!.Count);
            Classes.View3DObject view3DObject1_Copy = view3D.Objects[0];
            Assert.NotNull(view3DObject1_Copy);
            Assert.Equal(view3DObject1.Guid, view3DObject1_Copy!.Guid);
            Assert.NotNull(view3DObject1_Copy.Properties);
            Assert.Equal("Jakub", view3DObject1_Copy.Properties!["Owner"]);

            Core.xUnit.Query.SerializationCheck(view3D);

            Classes.View3D view3D_Copy = new(view3D);
            Assert.Equal(view3D.Name, view3D_Copy.Name);
            Assert.NotNull(view3D_Copy.Camera);
            Assert.Equal(view3D.Camera!.Name, view3D_Copy.Camera!.Name);
            Assert.Equal(view3D.Camera.FieldOfView, view3D_Copy.Camera.FieldOfView);
            Assert.Equal(view3D.Camera.AutoFrame, view3D_Copy.Camera.AutoFrame);
            Assert.Equal(view3D.Camera.Position!.X, view3D_Copy.Camera.Position!.X);
            Assert.NotNull(view3D_Copy.Lighting);
            Assert.Equal(view3D.Lighting!.Azimuth, view3D_Copy.Lighting!.Azimuth);
            Assert.NotNull(view3D_Copy.Settings);
            Assert.Equal(view3D.Settings!.Fog, view3D_Copy.Settings!.Fog);
            Assert.NotNull(view3D_Copy.DocumentCoordinateSystem);
            Assert.NotNull(view3D_Copy.WorkPlane);
            Assert.Equal(view3D.WorkPlane!.Origin!.Z, view3D_Copy.WorkPlane!.Origin!.Z);
            Assert.NotNull(view3D_Copy.Objects);
            Assert.Equal(view3D.Objects!.Count, view3D_Copy.Objects!.Count);
            DiGi.Geometry.Visual.Core.Classes.PointAppearance? pointAppearance_Copy = view3D_Copy.Objects[1].Appearance as DiGi.Geometry.Visual.Core.Classes.PointAppearance;
            Assert.NotNull(pointAppearance_Copy);
            Assert.Equal(6, pointAppearance_Copy!.Thickness);
            Classes.View3DObject view3DObject1_Copy_Copy = view3D_Copy.Objects[0];
            Assert.NotNull(view3DObject1_Copy_Copy);
            Assert.Equal(view3DObject1.Guid, view3DObject1_Copy_Copy!.Guid);
            Assert.NotNull(view3DObject1_Copy_Copy.Properties);
            Assert.Equal(view3DObject1_Copy.Properties!["Owner"], view3DObject1_Copy_Copy.Properties!["Owner"]);
        }
    }
}