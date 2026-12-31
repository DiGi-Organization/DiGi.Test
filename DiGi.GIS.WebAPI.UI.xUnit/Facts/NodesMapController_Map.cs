using DiGi.GIS.WebAPI.UI.Controllers;
using DiGi.GIS.WebAPI.UI.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the results map page (DiGi.GIS.WebAPI.UI#105): without a workflow it is a bad request; a visitor without a session is sent to sign in, with the page and its workflow as <c>returnUrl</c>; a signed-in one gets the view of that workflow. The service is asked only whether the session is good: the page's script reads the workflow with the visitor's own session.
        /// </summary>
        [Fact]
        public async Task NodesMapController_Map()
        {
            ScriptedWebApi scriptedWebApi = new((request, body) => new HttpResponseMessage(HttpStatusCode.OK));
            Guid guid = new("aaaaaaaa-1111-4111-8111-111111111111");

            NodesMapController nodesMapController = new(new HandlerHttpClientFactory(scriptedWebApi));

            DefaultHttpContext defaultHttpContext = new();
            defaultHttpContext.Request.Path = "/nodes/map";
            defaultHttpContext.Request.QueryString = new QueryString($"?id={guid}");
            nodesMapController.ControllerContext = new ControllerContext { HttpContext = defaultHttpContext };
            nodesMapController.Url = new UrlHelper(new ActionContext(defaultHttpContext, new RouteData(), new ActionDescriptor()));

            Assert.IsType<BadRequestResult>(await nodesMapController.MapAsync(null));
            Assert.IsType<BadRequestResult>(await nodesMapController.MapAsync(Guid.Empty));

            RedirectResult redirectResult = Assert.IsType<RedirectResult>(await nodesMapController.MapAsync(guid));
            Assert.Equal($"/login?returnUrl={Uri.EscapeDataString($"/nodes/map?id={guid}")}", redirectResult.Url);

            defaultHttpContext = new();
            defaultHttpContext.Request.Headers["Cookie"] = $"{DiGi.GIS.WebAPI.UI.Constants.Default.UserTokenCookieName}=test-token";
            nodesMapController.ControllerContext = new ControllerContext { HttpContext = defaultHttpContext };

            ViewResult viewResult = Assert.IsType<ViewResult>(await nodesMapController.MapAsync(guid));
            Assert.Equal(guid, Assert.IsType<NodesMapViewModel>(viewResult.Model).Id);

            Assert.Equal(DiGi.User.WebAPI.UI.Constants.Default.UserSessionUri, Assert.Single(scriptedWebApi.Requests).RequestUri?.ToString());
        }
    }
}
