using DiGi.GIS.WebAPI.Classes;
using Microsoft.AspNetCore.Mvc;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the session gate and the corner rule of <c>gis/ortoarea/areas</c> and <c>gis/ortoarea/labelsexport</c>: both answer 401 without a valid user token, and the export refuses a bounding box given with only some of its corners (or an invalid one) with 400 before any database read, rather than reading it as "every area".
        /// <para>The converters carry no connection, so a request that slipped past the corner rule would answer 500 - a 400 here can only come from the rule itself.</para>
        /// </summary>
        [Fact]
        public async Task OrtoAreaController_LabelsExport()
        {
            string path = OrtoAreaConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);

                OrtoAreaController controller_Anonymous = CreateOrtoAreaController(gISWebAPIConfigurationFileWatcher, supplyToken: false);

                Assert.IsType<UnauthorizedResult>(await controller_Anonymous.AreasAsync());
                Assert.IsType<UnauthorizedResult>(await controller_Anonymous.LabelsExportAsync(null, null, null, null));
                Assert.IsType<UnauthorizedResult>(await controller_Anonymous.LabelsExportAsync(0, 0, 100, 100));

                OrtoAreaController controller = CreateOrtoAreaController(gISWebAPIConfigurationFileWatcher, supplyToken: true);

                Assert.IsType<BadRequestObjectResult>(await controller.LabelsExportAsync(0, 0, 100, null));
                Assert.IsType<BadRequestObjectResult>(await controller.LabelsExportAsync(0, null, null, null));
                Assert.IsType<BadRequestObjectResult>(await controller.LabelsExportAsync(100, 0, 0, 100));
                Assert.IsType<BadRequestObjectResult>(await controller.LabelsExportAsync(0, 0, double.NaN, 100));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }
    }
}
