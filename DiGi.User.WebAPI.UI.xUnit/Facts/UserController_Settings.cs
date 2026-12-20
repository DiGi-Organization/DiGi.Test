using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="UserController.SetSettingsAsync(UserSettingsParameter?, System.Threading.CancellationToken)"/>: 401 without a cookie and 400 without a body, nothing asked either way; the names posted to <see cref="Constants.Default.UserSettingsUri"/> as <c>{"FirstName","LastName"}</c> (the wire names of the service's <c>UserSettings</c>, not camelCase) with the cookie token as <c>Bearer</c>; the stored record relayed as JSON; a refusal (400, 401, 404) relayed without its body and with the cookie left alone; an unreachable service 503.
        /// </summary>
        [Fact]
        public async Task UserController_SetSettingsAsync()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => httpRequestMessage.Headers.Authorization?.Parameter switch
            {
                "good-token" => UserServiceJson(HttpStatusCode.OK, """{"Email":"anna@example.test","FirstName":"Anna","LastName":"Nowak"}"""),
                "long-token" => UserServiceJson(HttpStatusCode.BadRequest, """{"traceId":"internal"}"""),
                "missing-token" => new HttpResponseMessage(HttpStatusCode.NotFound),
                _ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            });

            UserSettingsParameter userSettingsParameter = new() { FirstName = "Anna", LastName = "Nowak" };

            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).SetSettingsAsync(userSettingsParameter)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetSettingsAsync(null)));
            Assert.Empty(userServiceStub.Requests);

            ContentResult contentResult = Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetSettingsAsync(userSettingsParameter));
            Assert.Equal("""{"Email":"anna@example.test","FirstName":"Anna","LastName":"Nowak"}""", contentResult.Content);
            Assert.Equal("application/json", contentResult.ContentType);
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[^1].Method);
            Assert.Equal(Constants.Default.UserSettingsUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);
            Assert.Equal("""{"FirstName":"Anna","LastName":"Nowak"}""", userServiceStub.Requests[^1].Body);

            foreach ((string tokenString, int statusCode) in new (string, int)[] { ("long-token", StatusCodes.Status400BadRequest), ("missing-token", StatusCodes.Status404NotFound), ("expired-token", StatusCodes.Status401Unauthorized) })
            {
                DefaultHttpContext defaultHttpContext = HttpContext_User(tokenString);
                IActionResult actionResult = await UserController_Stub(userServiceStub, defaultHttpContext).SetSettingsAsync(userSettingsParameter);
                Assert.IsType<StatusCodeResult>(actionResult);
                Assert.Equal(statusCode, StatusCode(actionResult));
                Assert.Null(SetCookie_UserToken(defaultHttpContext.Response));
            }

            UserServiceStub userServiceStub_Down = new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made"));
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub_Down, HttpContext_User("good-token")).SetSettingsAsync(userSettingsParameter)));
        }

        /// <summary>
        /// Tests <see cref="UserController.Settings"/>: it answers a 302 to the Account tab for everybody, signed in or not, so the navigation link <c>~/settings</c> and every bookmark keep working while the sign-in check moved to the tab actions. Nothing is asked of the service either way - the pages fill themselves from <c>user/me</c>.
        /// </summary>
        [Fact]
        public void UserController_Settings()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));

            RedirectResult redirectResult = Assert.IsType<RedirectResult>(UserController_Settings_Page(userServiceStub, null));
            Assert.Equal("/settings/account", redirectResult.Url);

            RedirectResult redirectResult_SignedIn = Assert.IsType<RedirectResult>(UserController_Settings_Page(userServiceStub, "good-token"));
            Assert.Equal("/settings/account", redirectResult_SignedIn.Url);

            Assert.Empty(userServiceStub.Requests);
        }

        /// <summary>
        /// Gets what <see cref="UserController.Settings"/> answers for a request with or without the session cookie.
        /// </summary>
        private static IActionResult UserController_Settings_Page(UserServiceStub userServiceStub, string? tokenString)
        {
            DefaultHttpContext defaultHttpContext = HttpContext_User(tokenString);
            UserController userController = UserController_Stub(userServiceStub, defaultHttpContext);
            userController.Url = new UrlHelper(new ActionContext(defaultHttpContext, new RouteData(), new ActionDescriptor()));

            return userController.Settings();
        }
    }
}
