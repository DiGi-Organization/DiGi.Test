using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Infrastructure;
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
        /// Tests <see cref="UserController.LoginAsync(UserLoginParameter?, System.Threading.CancellationToken)"/> on success: 200 with no body, the credentials relayed to <see cref="Constants.Default.UserLoginUri"/> anonymously under their declared names, and the token written into a host-only (no <c>Domain</c>), <c>HttpOnly</c>, <c>Secure</c>, <c>SameSite=Lax</c>, <c>Path=/</c> session cookie.
        /// </summary>
        [Fact]
        public async Task UserController_LoginAsync_SignsIn()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"token":"issued-token"}"""));
            DefaultHttpContext defaultHttpContext = HttpContext_User(null);
            UserController userController = UserController_Stub(userServiceStub, defaultHttpContext);

            IActionResult actionResult = await userController.LoginAsync(new UserLoginParameter() { Email = "anna@example.test", Password = "secret" });

            Assert.IsType<OkResult>(actionResult);

            Assert.Single(userServiceStub.Requests);
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[0].Method);
            Assert.Equal(Constants.Default.UserLoginUri, userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Null(userServiceStub.Requests[0].Authorization);
            Assert.Equal("""{"Email":"anna@example.test","Password":"secret"}""", userServiceStub.Requests[0].Body);

            string? setCookie = SetCookie_UserToken(defaultHttpContext.Response);
            Assert.NotNull(setCookie);
            Assert.StartsWith($"{Constants.Default.UserTokenCookieName}=issued-token;", setCookie);
            Assert.Contains("path=/", setCookie, System.StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secure", setCookie, System.StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=lax", setCookie, System.StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", setCookie, System.StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("domain=", setCookie, System.StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("expires=", setCookie, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Tests <see cref="UserController.LoginAsync(UserLoginParameter?, System.Threading.CancellationToken)"/> on every failure, none of which writes a cookie: incomplete credentials 401 without asking the service; a refusal (401) and a service fault (500) relayed as they stand; an unreachable service 503; a 200 without a usable token 502.
        /// </summary>
        [Fact]
        public async Task UserController_LoginAsync_Refusals()
        {
            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"token":"issued-token"}"""));
            foreach (UserLoginParameter? userLoginParameter in new UserLoginParameter?[] { null, new() { Email = "anna@example.test" }, new() { Password = "secret" }, new() { Email = " ", Password = "secret" } })
            {
                DefaultHttpContext defaultHttpContext_Incomplete = HttpContext_User(null);
                Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub_Unused, defaultHttpContext_Incomplete).LoginAsync(userLoginParameter)));
                Assert.Null(SetCookie_UserToken(defaultHttpContext_Incomplete.Response));
            }

            Assert.Empty(userServiceStub_Unused.Requests);

            (UserServiceStub UserServiceStub, int StatusCode)[] cases =
            [
                (new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.Unauthorized)), StatusCodes.Status401Unauthorized),
                (new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.InternalServerError)), StatusCodes.Status500InternalServerError),
                (new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made")), StatusCodes.Status503ServiceUnavailable),
                (new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"jti":"x"}""")), StatusCodes.Status502BadGateway),
                (new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"token":""}""")), StatusCodes.Status502BadGateway),
            ];

            foreach ((UserServiceStub userServiceStub, int statusCode) in cases)
            {
                DefaultHttpContext defaultHttpContext = HttpContext_User(null);

                IActionResult actionResult = await UserController_Stub(userServiceStub, defaultHttpContext).LoginAsync(new UserLoginParameter() { Email = "anna@example.test", Password = "wrong" });

                Assert.Equal(statusCode, StatusCode(actionResult));
                Assert.Null(SetCookie_UserToken(defaultHttpContext.Response));
            }
        }

        /// <summary>
        /// Tests <see cref="UserController.LoginPageAsync(string?, string?, System.Threading.CancellationToken)"/>: a local <c>returnUrl</c> - a tab address with its query string included - is kept, while a scheme, a host, the protocol-relative <c>//</c> and the backslash <c>/\</c> forms are replaced by the site root, so the sign-in page cannot redirect to another site.
        /// </summary>
        [Fact]
        public async Task UserController_Login_ReturnUrl()
        {
            Assert.Equal("/view3d?x=1", await ReturnUrlAsync("/view3d?x=1"));
            Assert.Equal("/settings/nodes", await ReturnUrlAsync("/settings/nodes"));
            Assert.Equal("/settings/nodes/pair?code=abc", await ReturnUrlAsync("/settings/nodes/pair?code=abc"));
            Assert.Equal("/", await ReturnUrlAsync("https://example.org/"));
            Assert.Equal("/", await ReturnUrlAsync("//example.org/"));
            Assert.Equal("/", await ReturnUrlAsync("/\\example.org/"));
            Assert.Equal("/", await ReturnUrlAsync("example.org"));
            Assert.Equal("/", await ReturnUrlAsync(null));
        }

        /// <summary>
        /// Gets the return address <see cref="UserController.LoginPageAsync(string?, string?, System.Threading.CancellationToken)"/> hands its view for a requested one.
        /// </summary>
        private static async Task<string?> ReturnUrlAsync(string? returnUrl)
        {
            DefaultHttpContext defaultHttpContext = HttpContext_User(null);
            UserController userController = UserController_Stub(new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK)), defaultHttpContext);
            userController.Url = new UrlHelper(new ActionContext(defaultHttpContext, new RouteData(), new ActionDescriptor()));

            Assert.IsType<ViewResult>(await userController.LoginPageAsync(returnUrl));

            return userController.ViewData["ReturnUrl"] as string;
        }

        /// <summary>
        /// Gets the status code an action result answers with.
        /// </summary>
        private static int? StatusCode(IActionResult actionResult)
        {
            return actionResult switch
            {
                IStatusCodeActionResult statusCodeActionResult => statusCodeActionResult.StatusCode,
                _ => null
            };
        }
    }
}
