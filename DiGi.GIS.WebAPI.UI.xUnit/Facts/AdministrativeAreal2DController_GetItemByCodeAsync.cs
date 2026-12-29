using DiGi.GIS.Classes;
using DiGi.GIS.Enums;
using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Enums;
using DiGi.GIS.WebAPI.UI.Controllers;
using DiGi.GIS.WebAPI.UI.ViewModels;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the item-by-code page hands its view the <see cref="AdministrativeAreal2DViewModel"/> the view declares, filled with the area, its reference, its path and its children.
        /// <para>The page used to pass the bare area, which the view refuses with an InvalidOperationException, so every known code answered 500. An unknown code keeps its 204 and a blank one its 400.</para>
        /// </summary>
        [Fact]
        public async Task GetItemByCodeAsync()
        {
            AdministrativeAreal2DReference administrativeAreal2DReference = new() { Id = 7, Code = "0201", Name = "county", AdministrativeArealType = AdministrativeArealType.County };
            AdministrativeAreal2DReference administrativeAreal2DReference_Child = new() { Id = 8, Code = "020101", Name = "municipality", AdministrativeArealType = AdministrativeArealType.Municipality };
            AdministrativeAreal2DReferencePath administrativeAreal2DReferencePath = new([administrativeAreal2DReference]);
            AdministrativeDivision administrativeDivision = new(Guid.NewGuid(), "reference", "0201", null, AdministrativeDivisionType.county, "county");

            ScriptedWebApi scriptedWebApi = new((request, body) =>
            {
                string path = request.RequestUri!.AbsolutePath;
                string? json = path[(path.LastIndexOf('/') + 1)..] switch
                {
                    "itembycode" or "itembyid" => Core.Convert.ToSystem_String(administrativeDivision),
                    "administrativeareal2Dreferencebycode" => Core.Convert.ToSystem_String(administrativeAreal2DReference),
                    "administrativeareal2Dreferencepathbyid" => Core.Convert.ToSystem_String(administrativeAreal2DReferencePath),
                    "administrativeareal2Dreferencesbyadministrativearealtype" => Core.Convert.ToSystem_String(administrativeAreal2DReference_Child),
                    _ => null
                };

                return json is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            });

            IActionResult result = await new AdministrativeAreal2DController(new ScriptedHttpClientFactory(scriptedWebApi)).GetItemByCodeAsync("0201");

            ViewResult viewResult = Assert.IsType<ViewResult>(result);
            Assert.Equal("AdministrativeAreal2DView", viewResult.ViewName);
            AdministrativeAreal2DViewModel administrativeAreal2DViewModel = Assert.IsType<AdministrativeAreal2DViewModel>(viewResult.Model);
            Assert.Equal("county", administrativeAreal2DViewModel.AdministrativeAreal2D?.Name);
            Assert.Equal(7, administrativeAreal2DViewModel.AdministrativeAreal2DReference?.Id);
            Assert.NotNull(administrativeAreal2DViewModel.AdministrativeAreal2DReferencePath);
            Assert.NotNull(administrativeAreal2DViewModel.AdministrativeAreal2DReferences);
            Assert.Equal(8, Assert.Single(administrativeAreal2DViewModel.AdministrativeAreal2DReferences!).Id);

            // An unknown code keeps the route's 204, a blank one its 400.
            IActionResult result_Unknown = await new AdministrativeAreal2DController(new StubHttpClientFactory(StubWebApi.Answer(HttpStatusCode.NotFound, string.Empty))).GetItemByCodeAsync("9999");
            Assert.IsType<NoContentResult>(result_Unknown);

            IActionResult result_Blank = await new AdministrativeAreal2DController(new ScriptedHttpClientFactory(scriptedWebApi)).GetItemByCodeAsync(" ");
            Assert.IsType<BadRequestResult>(result_Blank);
        }
    }
}
