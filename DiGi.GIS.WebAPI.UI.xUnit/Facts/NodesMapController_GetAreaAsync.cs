using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Enums;
using DiGi.GIS.WebAPI.UI.Controllers;
using DiGi.GIS.WebAPI.UI.ViewModels;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the area lookup of the results map (DiGi.GIS.WebAPI.UI#105): the code and the name of one county part, read by its identifier; an invalid identifier is refused before anything is asked, and an area the service does not know is a 404.
        /// </summary>
        [Fact]
        public async Task NodesMapController_GetAreaAsync()
        {
            AdministrativeAreal2DReference administrativeAreal2DReference = new()
            {
                Id = 1465,
                Code = "1465",
                Name = "Warszawa",
                AdministrativeArealType = AdministrativeArealType.County
            };

            string? json = Core.Convert.ToSystem_String(administrativeAreal2DReference);

            ScriptedWebApi scriptedWebApi = new((request, body) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json!) });
            NodesMapController nodesMapController = new(new HandlerHttpClientFactory(scriptedWebApi));

            Assert.IsType<BadRequestResult>(await nodesMapController.GetAreaAsync(0));
            Assert.Empty(scriptedWebApi.Requests);

            OkObjectResult okObjectResult = Assert.IsType<OkObjectResult>(await nodesMapController.GetAreaAsync(1465));
            NodesMapAreaViewModel nodesMapAreaViewModel = Assert.IsType<NodesMapAreaViewModel>(okObjectResult.Value);
            Assert.Equal("1465", nodesMapAreaViewModel.Code);
            Assert.Equal("Warszawa", nodesMapAreaViewModel.Name);
            Assert.Contains("id=1465", Assert.Single(scriptedWebApi.Requests).RequestUri!.Query);

            ScriptedWebApi scriptedWebApi_Missing = new((request, body) => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(string.Empty) });

            Assert.IsType<NotFoundResult>(await new NodesMapController(new HandlerHttpClientFactory(scriptedWebApi_Missing)).GetAreaAsync(1465));
        }
    }
}
