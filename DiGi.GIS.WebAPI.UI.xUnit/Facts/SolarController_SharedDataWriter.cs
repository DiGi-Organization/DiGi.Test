using DiGi.Analytical.Building.Classes;
using DiGi.GIS.WebAPI.UI.ViewModels;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a signed-in account the route says may not write shared data gets its solar result with no error and no write request: the view comes back as it does for any other account, the read is sent once with the bearer token and answered false, and <c>setsolarradiation</c> is never called - so there is no pointless request and no expected refusal in the log to warn about.
        /// <para>Reference: DiGi.GIS.WebAPI.UI#104.</para>
        /// </summary>
        [Fact]
        public async Task SolarController_SharedDataWriter_MayNotWrite()
        {
            BuildingModel buildingModel = SolarStoreFixture_BuildingModel();

            // A stored result for another weather source, so this request would rebuild and store it.
            ScriptedWebApi scriptedWebApi = SolarStoreFixture_ScriptedWebApi(buildingModel, SolarFixture_EPWFile(), SolarStoreFixture_Result(buildingModel, "16"), sharedDataWriter: false);

            SolarRadiationViewModel solarRadiationViewModel = Assert.IsType<SolarRadiationViewModel>(Assert.IsType<OkObjectResult>(await SolarStoreFixture_Controller(scriptedWebApi, true).GetViewByBuildingModelIdAsync(7, 1465, null)).Value);
            Assert.Equal("Rebuilt", solarRadiationViewModel.Source);
            Assert.False(solarRadiationViewModel.Saved);
            Assert.True(solarRadiationViewModel.SignedIn);
            Assert.False(solarRadiationViewModel.SharedDataWriter);

            // The result is shown in full: nothing about the account reached the visitor as an error.
            Assert.Equal(5, solarRadiationViewModel.Surfaces.Count);

            (HttpMethod Method, Uri? RequestUri, string? Body) request_Read = Assert.Single(SolarStoreFixture_Requests(scriptedWebApi, "/user/shareddatawriter"));
            Assert.Equal(HttpMethod.Get, request_Read.Method);
            Assert.Equal($"Bearer {SolarStoreFixture_Token}", scriptedWebApi.Authorizations[scriptedWebApi.Requests.IndexOf(request_Read)]);

            // The whole point: an account that may not write is never sent a write request.
            Assert.Empty(SolarStoreFixture_Requests(scriptedWebApi, "/gis/buildingsolarradiation/setsolarradiation"));
        }

        /// <summary>
        /// Verifies that an account the route says may write shared data stores as before: the read is answered true, the write is posted with the bearer token and the view reports it saved. An anonymous request asks the read nothing at all - there is no token to ask for - and stores nothing, as it did before this route was used.
        /// <para>Reference: DiGi.GIS.WebAPI.UI#104.</para>
        /// </summary>
        [Fact]
        public async Task SolarController_SharedDataWriter_MayWrite()
        {
            BuildingModel buildingModel = SolarStoreFixture_BuildingModel();
            ScriptedWebApi scriptedWebApi = SolarStoreFixture_ScriptedWebApi(buildingModel, SolarFixture_EPWFile(), SolarStoreFixture_Result(buildingModel, "16"));

            SolarRadiationViewModel solarRadiationViewModel = Assert.IsType<SolarRadiationViewModel>(Assert.IsType<OkObjectResult>(await SolarStoreFixture_Controller(scriptedWebApi, true).GetViewByBuildingModelIdAsync(7, 1465, null)).Value);
            Assert.Equal("Rebuilt", solarRadiationViewModel.Source);
            Assert.True(solarRadiationViewModel.Saved);
            Assert.True(solarRadiationViewModel.SharedDataWriter);
            Assert.Equal(5, solarRadiationViewModel.Surfaces.Count);

            Assert.Single(SolarStoreFixture_Requests(scriptedWebApi, "/user/shareddatawriter"));
            Assert.Single(SolarStoreFixture_Requests(scriptedWebApi, "/gis/buildingsolarradiation/setsolarradiation"));

            ScriptedWebApi scriptedWebApi_Anonymous = SolarStoreFixture_ScriptedWebApi(buildingModel, SolarFixture_EPWFile(), SolarStoreFixture_Result(buildingModel, "16"));
            SolarRadiationViewModel solarRadiationViewModel_Anonymous = Assert.IsType<SolarRadiationViewModel>(Assert.IsType<OkObjectResult>(await SolarStoreFixture_Controller(scriptedWebApi_Anonymous, false).GetViewByBuildingModelIdAsync(7, 1465, null)).Value);
            Assert.False(solarRadiationViewModel_Anonymous.SignedIn);
            Assert.Null(solarRadiationViewModel_Anonymous.SharedDataWriter);
            Assert.Empty(SolarStoreFixture_Requests(scriptedWebApi_Anonymous, "/user/shareddatawriter"));
            Assert.Empty(SolarStoreFixture_Requests(scriptedWebApi_Anonymous, "/gis/buildingsolarradiation/setsolarradiation"));
        }

        /// <summary>
        /// Verifies that a read that fails is treated as "may not write": the route answers 500, the result is still shown with no error, and no write request is sent - a failure of the route can never be read as a yes.
        /// <para>Reference: DiGi.GIS.WebAPI.UI#104.</para>
        /// </summary>
        [Fact]
        public async Task SolarController_SharedDataWriter_RouteFailure()
        {
            BuildingModel buildingModel = SolarStoreFixture_BuildingModel();
            ScriptedWebApi scriptedWebApi = SolarStoreFixture_ScriptedWebApi(buildingModel, SolarFixture_EPWFile(), SolarStoreFixture_Result(buildingModel, "16"), sharedDataWriter: null);

            SolarRadiationViewModel solarRadiationViewModel = Assert.IsType<SolarRadiationViewModel>(Assert.IsType<OkObjectResult>(await SolarStoreFixture_Controller(scriptedWebApi, true).GetViewByBuildingModelIdAsync(7, 1465, null)).Value);
            Assert.Equal("Rebuilt", solarRadiationViewModel.Source);
            Assert.False(solarRadiationViewModel.Saved);
            Assert.False(solarRadiationViewModel.SharedDataWriter);
            Assert.Equal(5, solarRadiationViewModel.Surfaces.Count);

            Assert.Single(SolarStoreFixture_Requests(scriptedWebApi, "/user/shareddatawriter"));
            Assert.Empty(SolarStoreFixture_Requests(scriptedWebApi, "/gis/buildingsolarradiation/setsolarradiation"));
        }

        /// <summary>
        /// Verifies that a write the service refuses with 400 still shows the result with no error, and that the view says the account may write: the refusal of the write is not the refusal of the account, so it keeps the wording it had before this route was used rather than the one for an account that may not write.
        /// <para>Reference: DiGi.GIS.WebAPI.UI#104.</para>
        /// </summary>
        [Fact]
        public async Task SolarController_SharedDataWriter_RefusedWriteStillShowsTheResult()
        {
            BuildingModel buildingModel = SolarStoreFixture_BuildingModel();
            ScriptedWebApi scriptedWebApi = SolarStoreFixture_ScriptedWebApi(buildingModel, SolarFixture_EPWFile(), SolarStoreFixture_Result(buildingModel, "16"), HttpStatusCode.BadRequest);

            SolarRadiationViewModel solarRadiationViewModel = Assert.IsType<SolarRadiationViewModel>(Assert.IsType<OkObjectResult>(await SolarStoreFixture_Controller(scriptedWebApi, true).GetViewByBuildingModelIdAsync(7, 1465, null)).Value);
            Assert.Equal("Rebuilt", solarRadiationViewModel.Source);
            Assert.False(solarRadiationViewModel.Saved);
            Assert.True(solarRadiationViewModel.SignedIn);
            Assert.True(solarRadiationViewModel.SharedDataWriter);
            Assert.Equal(5, solarRadiationViewModel.Surfaces.Count);

            Assert.Single(SolarStoreFixture_Requests(scriptedWebApi, "/user/shareddatawriter"));
            Assert.Single(SolarStoreFixture_Requests(scriptedWebApi, "/gis/buildingsolarradiation/setsolarradiation"));
        }
    }
}
