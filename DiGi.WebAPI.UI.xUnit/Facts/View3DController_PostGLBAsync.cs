using DiGi.GLTF.Classes;
using DiGi.WebAPI.UI.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the refusals of <see cref="View3DController.PostGLBAsync"/>: no files 400, invalid JSON 400 naming the file,
        /// an upload over the limit 413, a held conversion gate 503, and nothing drawable 204 with the summary header still set.
        /// </summary>
        [Fact]
        public async Task View3DController_PostGLBAsync_Refusals()
        {
            using SemaphoreSlim semaphoreSlim = new(1, 1);

            View3DController view3DController = View3DController_Create(semaphoreSlim);
            IActionResult actionResult = await view3DController.PostGLBAsync(null, CancellationToken.None);
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));

            view3DController = View3DController_Create(semaphoreSlim);
            actionResult = await view3DController.PostGLBAsync([], CancellationToken.None);
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));

            view3DController = View3DController_Create(semaphoreSlim);
            actionResult = await view3DController.PostGLBAsync([View3DController_FormFile("good.json", "{}"), View3DController_FormFile("broken.json", "{ \"a\": ,}")], CancellationToken.None);
            Assert.Equal(StatusCodes.Status400BadRequest, View3DController_StatusCode(actionResult));
            string? message = Assert.IsType<BadRequestObjectResult>(actionResult).Value as string;
            Assert.NotNull(message);
            Assert.StartsWith("broken.json: not valid JSON", message);

            // The length is declared, not allocated: the gate reads FormFile.Length before any byte.
            view3DController = View3DController_Create(semaphoreSlim);
            FormFile formFile_Large = new(new MemoryStream([]), 0, Constants.Default.View3DMaxUploadBytes + 1L, "files", "large.json");
            actionResult = await view3DController.PostGLBAsync([formFile_Large], CancellationToken.None);
            Assert.Equal(StatusCodes.Status413PayloadTooLarge, View3DController_StatusCode(actionResult));

            using (SemaphoreSlim semaphoreSlim_Held = new(0, 1))
            {
                view3DController = View3DController_Create(semaphoreSlim_Held);
                actionResult = await view3DController.PostGLBAsync([View3DController_FormFile("a.json", "{}")], CancellationToken.None);
                Assert.Equal(StatusCodes.Status503ServiceUnavailable, View3DController_StatusCode(actionResult));
                Assert.Equal(0, semaphoreSlim_Held.CurrentCount);
            }

            view3DController = View3DController_Create(semaphoreSlim);
            actionResult = await view3DController.PostGLBAsync([View3DController_FormFile("plain.json", "{ \"Name\": \"nothing to draw\", \"Items\": [1, 2] }")], CancellationToken.None);
            Assert.IsType<NoContentResult>(actionResult);
            Assert.True(view3DController.Response.Headers.ContainsKey(Constants.Default.View3DSummaryHeaderName));

            // Every path released the gate.
            Assert.Equal(1, semaphoreSlim.CurrentCount);
        }

        /// <summary>
        /// Tests that <see cref="View3DController.PostGLBAsync"/> answers the mixed fixture (DiGi.Test/files/View3D_Mixed.json)
        /// with a binary glTF and a one-line summary header that reads back as a <see cref="GLTFConversionSummary"/>.
        /// </summary>
        [Fact]
        public async Task View3DController_PostGLBAsync()
        {
            string? path = Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "View3D_Mixed.json");
            Assert.NotNull(path);
            Assert.True(File.Exists(path), path);

            using SemaphoreSlim semaphoreSlim = new(1, 1);
            View3DController view3DController = View3DController_Create(semaphoreSlim);

            IActionResult actionResult = await view3DController.PostGLBAsync([View3DController_FormFile("View3D_Mixed.json", File.ReadAllText(path))], CancellationToken.None);

            FileContentResult fileContentResult = Assert.IsType<FileContentResult>(actionResult);
            Assert.Equal("model/gltf-binary", fileContentResult.ContentType);
            Assert.True(fileContentResult.FileContents.Length > 20);
            Assert.Equal("glTF", Encoding.ASCII.GetString(fileContentResult.FileContents, 0, 4));

            string summary = view3DController.Response.Headers[Constants.Default.View3DSummaryHeaderName].ToString();
            Assert.False(string.IsNullOrWhiteSpace(summary));
            Assert.DoesNotContain('\n', summary);

            GLTFConversionSummary gLTFConversionSummary = new(JsonNode.Parse(summary) as JsonObject);
            Assert.NotNull(gLTFConversionSummary.Drawn);
            Assert.Equal(1, gLTFConversionSummary.Drawn["VisualPolygonal3D"]);
            Assert.Equal(1, gLTFConversionSummary.Drawn["Polygon2D"]);
            Assert.Equal(1, gLTFConversionSummary.Drawn["Line3D"]);
            Assert.True(gLTFConversionSummary.NotDrawn is null || gLTFConversionSummary.NotDrawn.Count == 0);
            Assert.Equal(1, gLTFConversionSummary.Hidden);

            Assert.Equal(1, semaphoreSlim.CurrentCount);
        }

        private static View3DController View3DController_Create(SemaphoreSlim semaphoreSlim)
        {
            return new View3DController(semaphoreSlim)
            {
                ControllerContext = new ControllerContext() { HttpContext = new DefaultHttpContext() }
            };
        }

        private static FormFile View3DController_FormFile(string fileName, string json)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", fileName);
        }

        private static int? View3DController_StatusCode(IActionResult actionResult)
        {
            return actionResult switch
            {
                IStatusCodeActionResult statusCodeActionResult => statusCodeActionResult.StatusCode,
                _ => null,
            };
        }
    }
}
