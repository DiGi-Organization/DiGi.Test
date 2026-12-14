using System.Net;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the label export relay: a 200 CSV body is served as the page's <c>text/csv</c> file with its bytes unchanged (a quoted cell, a comma inside a quote and a non-ASCII interpreter name included); the upstream 404 - a GIS Web API that does not offer the export yet, on which the page builds the file itself - stays a 404; a 200 without bytes is a 502 content fault; and a bounding box missing a corner is refused with 400 before any upstream request, never relayed as "every area".
        /// </summary>
        [Fact]
        public async Task OrtoDataController_AreaExport_Relay()
        {
            string path = OrtoAreaAction_Path(OrtoAreaAction.Export);
            const string csv = "area_key,bbox\r\n500000_150000,\"500000,150000,500100,150200\"\r\nn,\"Zoża \"\"Z\"\"\"\r\n";

            RouteStubWebApi routeStubWebApi_200 = new RouteStubWebApi().Answer(path, HttpStatusCode.OK, csv);
            FileContentResult fileContentResult = Assert.IsType<FileContentResult>(await InvokeOrtoAreaActionAsync(OrtoAreaAction.Export, routeStubWebApi_200, true, null));
            Assert.Equal("text/csv; charset=utf-8", fileContentResult.ContentType);
            Assert.Equal(Encoding.UTF8.GetBytes(csv), fileContentResult.FileContents);

            RouteStubWebApi routeStubWebApi_404 = new RouteStubWebApi().Answer(path, HttpStatusCode.NotFound, string.Empty);
            Assert.Equal(404, Assert.IsType<StatusCodeResult>(await InvokeOrtoAreaActionAsync(OrtoAreaAction.Export, routeStubWebApi_404, true, null)).StatusCode);

            RouteStubWebApi routeStubWebApi_Empty = new RouteStubWebApi().Answer(path, HttpStatusCode.OK, string.Empty);
            Assert.Equal(502, Assert.IsType<StatusCodeResult>(await InvokeOrtoAreaActionAsync(OrtoAreaAction.Export, routeStubWebApi_Empty, true, null)).StatusCode);

            RouteStubWebApi routeStubWebApi_Missing = new RouteStubWebApi().Answer(path, HttpStatusCode.OK, csv);
            Assert.IsType<BadRequestResult>(await CreateOrtoDataController(routeStubWebApi_Missing, true, null).GetAreaExportAsync(OrtoAreaX1, null, OrtoAreaX2, OrtoAreaY2));
            Assert.Null(routeStubWebApi_Missing.LastRequest);
        }
    }
}
