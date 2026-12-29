using DiGi.Geometry.Spatial.Classes;
using DiGi.GLTF.Classes;
using DiGi.WebAPI.UI.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="View3DEditController.PostCreate"/>: a box from two corners, a work plane and a height answers a
        /// <see cref="View3DObject"/> holding a <see cref="PolygonalFaceExtrusion"/> with the name and layer; an unknown type and
        /// a malformed point answer 400, collinear triangle points 422.
        /// </summary>
        [Fact]
        public void View3DEditController_PostCreate()
        {
            using SemaphoreSlim semaphoreSlim = new(1, 1);
            View3DEditController view3DEditController = View3DEditController_Create(semaphoreSlim);

            IActionResult actionResult = view3DEditController.PostCreate(JsonNode.Parse("""
                { "Type": "Box", "Points": [[0, 0, 0], [2, 3, 0]], "Plane": { "Origin": [0, 0, 0], "AxisX": [1, 0, 0], "AxisY": [0, 1, 0] },
                  "Vector": [0, 0, 4], "Name": "Block", "Layer": "Massing" }
                """) as JsonObject);
            View3DObject view3DObject = View3DEditController_View3DObject(actionResult);
            Assert.NotEqual(Guid.Empty, view3DObject.Guid);
            Assert.Equal("Block", view3DObject.Name);
            Assert.Equal("Massing", view3DObject.Layer);
            PolygonalFaceExtrusion polygonalFaceExtrusion = Assert.IsType<PolygonalFaceExtrusion>(view3DObject.Geometry);
            Assert.Equal(4, polygonalFaceExtrusion.Vector!.Length, 9);

            actionResult = view3DEditController.PostCreate(JsonNode.Parse("""{ "Type": "Sphere", "Points": [[0, 0, 0]] }""") as JsonObject);
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));

            actionResult = view3DEditController.PostCreate(JsonNode.Parse("""{ "Type": "Point3D", "Points": [[0, 0]] }""") as JsonObject);
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));

            actionResult = view3DEditController.PostCreate(JsonNode.Parse("""{ "Type": "Triangle3D", "Points": [[0, 0, 0], [1, 0, 0], [2, 0, 0]] }""") as JsonObject);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, View3DController_StatusCode(actionResult));

            actionResult = view3DEditController.PostCreate(null);
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));
        }

        /// <summary>
        /// Tests <see cref="View3DEditController.PostMove"/> and <see cref="View3DEditController.PostRotate"/>: a point moved by
        /// (1, 2, 3) and rotated 90 degrees about Z through the origin keeps its Guid; a zero axis answers 400.
        /// </summary>
        [Fact]
        public void View3DEditController_PostMove_PostRotate()
        {
            using SemaphoreSlim semaphoreSlim = new(1, 1);
            View3DEditController view3DEditController = View3DEditController_Create(semaphoreSlim);

            View3DObject view3DObject = GLTF.Create.View3DObject(new Point3D(1, 0, 0), "P")!;
            JsonArray jsonArray = [Core.Convert.ToJson(view3DObject)];

            IActionResult actionResult = view3DEditController.PostMove(new JsonObject() { ["Objects"] = jsonArray.DeepClone(), ["Vector"] = new JsonArray(1, 2, 3) });
            View3DObject view3DObject_Moved = Assert.Single(View3DEditController_View3DObjects(actionResult, "Objects"));
            Assert.Equal(view3DObject.Guid, view3DObject_Moved.Guid);
            Point3D point3D = Assert.IsType<Point3D>(view3DObject_Moved.Geometry);
            Assert.Equal(2, point3D.X, 9);
            Assert.Equal(2, point3D.Y, 9);
            Assert.Equal(3, point3D.Z, 9);

            actionResult = view3DEditController.PostRotate(new JsonObject() { ["Objects"] = jsonArray.DeepClone(), ["Origin"] = new JsonArray(0, 0, 0), ["Axis"] = new JsonArray(0, 0, 1), ["Angle"] = 90 });
            View3DObject view3DObject_Rotated = Assert.Single(View3DEditController_View3DObjects(actionResult, "Objects"));
            point3D = Assert.IsType<Point3D>(view3DObject_Rotated.Geometry);
            Assert.Equal(0, point3D.X, 9);
            Assert.Equal(1, point3D.Y, 9);

            actionResult = view3DEditController.PostRotate(new JsonObject() { ["Objects"] = jsonArray.DeepClone(), ["Origin"] = new JsonArray(0, 0, 0), ["Axis"] = new JsonArray(0, 0, 0), ["Angle"] = 90 });
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));

            actionResult = view3DEditController.PostMove(new JsonObject() { ["Objects"] = new JsonArray(), ["Vector"] = new JsonArray(1, 2, 3) });
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));
        }

        /// <summary>
        /// Tests <see cref="View3DEditController.PostBoolean"/> on two 2 x 2 x 2 boxes offset by 1 in X: the union answers one
        /// object and removes both operands, a difference without a second set and an unknown operation answer 400, and a
        /// segment operand answers 422.
        /// </summary>
        [Fact]
        public void View3DEditController_PostBoolean()
        {
            using SemaphoreSlim semaphoreSlim = new(1, 1);
            View3DEditController view3DEditController = View3DEditController_Create(semaphoreSlim);

            View3DObject view3DObject_1 = View3DEditController_Box(0);
            View3DObject view3DObject_2 = View3DEditController_Box(1);

            IActionResult actionResult = view3DEditController.PostBoolean("Union", new JsonObject() { ["Objects"] = new JsonArray(Core.Convert.ToJson(view3DObject_1), Core.Convert.ToJson(view3DObject_2)) });
            Assert.Single(View3DEditController_View3DObjects(actionResult, "Objects"));
            JsonObject jsonObject = View3DEditController_JsonObject(actionResult);
            JsonArray jsonArray_Removed = Assert.IsType<JsonArray>(jsonObject["Removed"]);
            Assert.Equal(2, jsonArray_Removed.Count);
            Assert.Equal(view3DObject_1.Guid.ToString(), jsonArray_Removed[0]!.GetValue<string>());

            actionResult = view3DEditController.PostBoolean("Difference", new JsonObject() { ["Objects"] = new JsonArray(Core.Convert.ToJson(view3DObject_1), Core.Convert.ToJson(view3DObject_2)) });
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));

            actionResult = view3DEditController.PostBoolean("Xor", new JsonObject() { ["Objects"] = new JsonArray(Core.Convert.ToJson(view3DObject_1), Core.Convert.ToJson(view3DObject_2)) });
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));

            actionResult = view3DEditController.PostBoolean("Difference", new JsonObject() { ["Objects"] = new JsonArray(Core.Convert.ToJson(view3DObject_1)), ["Objects_Second"] = new JsonArray(Core.Convert.ToJson(view3DObject_2)) });
            Assert.Single(View3DEditController_View3DObjects(actionResult, "Objects"));

            View3DObject view3DObject_Segment = GLTF.Create.View3DObject(new Segment3D(new Point3D(0, 0, 0), new Point3D(1, 0, 0)))!;
            actionResult = view3DEditController.PostBoolean("Union", new JsonObject() { ["Objects"] = new JsonArray(Core.Convert.ToJson(view3DObject_1), Core.Convert.ToJson(view3DObject_Segment)) });
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, View3DController_StatusCode(actionResult));
        }

        /// <summary>
        /// Tests <see cref="View3DEditController.PostGLBAsync"/> and <see cref="View3DEditController.PostDocumentAsync"/>: a document
        /// with a box answers a binary glTF with the summary header; an empty document answers 204; a geometry file becomes a
        /// document; a non-geometry file answers 422 with the reason; a held gate answers 503 and every path releases the gate.
        /// </summary>
        [Fact]
        public async Task View3DEditController_PostGLBAsync_PostDocumentAsync()
        {
            using SemaphoreSlim semaphoreSlim = new(1, 1);
            View3DEditController view3DEditController = View3DEditController_Create(semaphoreSlim);

            View3D view3D = new(null, null, null, null, null, null, [View3DEditController_Box(0)]);
            IActionResult actionResult = await view3DEditController.PostGLBAsync(Core.Convert.ToJson(view3D), CancellationToken.None);
            FileContentResult fileContentResult = Assert.IsType<FileContentResult>(actionResult);
            Assert.Equal("glTF", Encoding.ASCII.GetString(fileContentResult.FileContents, 0, 4));
            GLTFConversionSummary gLTFConversionSummary = new(JsonNode.Parse(view3DEditController.Response.Headers[Constants.Default.View3DSummaryHeaderName].ToString()) as JsonObject);
            Assert.Equal(1, gLTFConversionSummary.Drawn!["PolygonalFaceExtrusion"]);

            view3DEditController = View3DEditController_Create(semaphoreSlim);
            actionResult = await view3DEditController.PostGLBAsync(Core.Convert.ToJson(new View3D(null, null, null, null, null, null, null)), CancellationToken.None);
            Assert.IsType<NoContentResult>(actionResult);

            view3DEditController = View3DEditController_Create(semaphoreSlim);
            string json_Point = Core.Convert.ToSystem_String(new Point3D(1, 2, 3))!;
            actionResult = await view3DEditController.PostDocumentAsync([View3DController_FormFile("point.json", json_Point)], CancellationToken.None);
            View3D view3D_Document = new(View3DEditController_JsonObject(actionResult));
            Assert.IsType<Point3D>(Assert.Single(view3D_Document.Objects!).Geometry);

            view3DEditController = View3DEditController_Create(semaphoreSlim);
            string json_Camera = Core.Convert.ToSystem_String(new GLTFCamera(null, new Point3D(0, 0, 10), new Point3D(0, 0, 0), 50, false))!;
            actionResult = await view3DEditController.PostDocumentAsync([View3DController_FormFile("camera.json", json_Camera)], CancellationToken.None);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, View3DController_StatusCode(actionResult));
            Assert.Contains("GLTFCamera", Assert.IsType<UnprocessableEntityObjectResult>(actionResult).Value as string);

            using (SemaphoreSlim semaphoreSlim_Held = new(0, 1))
            {
                view3DEditController = View3DEditController_Create(semaphoreSlim_Held);
                actionResult = await view3DEditController.PostGLBAsync(Core.Convert.ToJson(view3D), CancellationToken.None);
                Assert.Equal(StatusCodes.Status503ServiceUnavailable, View3DController_StatusCode(actionResult));
            }

            Assert.Equal(1, semaphoreSlim.CurrentCount);
        }

        private static View3DEditController View3DEditController_Create(SemaphoreSlim semaphoreSlim)
        {
            return new View3DEditController(semaphoreSlim)
            {
                ControllerContext = new ControllerContext() { HttpContext = new DefaultHttpContext() }
            };
        }

        private static View3DObject View3DEditController_Box(double x)
        {
            Plane plane = new(new Point3D(0, 0, 0), new Vector3D(1, 0, 0), new Vector3D(0, 1, 0));
            Geometry.Spatial.Interfaces.IGeometry3D? geometry3D = GLTF.Create.Geometry3D(GLTF.Constants.Geometry3DType.Box, [new Point3D(x, 0, 0), new Point3D(x + 2, 2, 0)], plane, new Vector3D(0, 0, 2), null);
            return GLTF.Create.View3DObject(geometry3D)!;
        }

        private static JsonObject View3DEditController_JsonObject(IActionResult actionResult)
        {
            ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
            Assert.Equal("application/json", contentResult.ContentType);
            return Assert.IsType<JsonObject>(JsonNode.Parse(contentResult.Content!));
        }

        private static View3DObject View3DEditController_View3DObject(IActionResult actionResult)
        {
            return new View3DObject(View3DEditController_JsonObject(actionResult));
        }

        private static List<View3DObject> View3DEditController_View3DObjects(IActionResult actionResult, string name)
        {
            JsonArray jsonArray = Assert.IsType<JsonArray>(View3DEditController_JsonObject(actionResult)[name]);
            return [.. jsonArray.Select(x => new View3DObject((JsonObject)x!))];
        }
    }
}
