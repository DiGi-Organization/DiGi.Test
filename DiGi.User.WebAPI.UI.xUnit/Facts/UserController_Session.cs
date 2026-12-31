using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="UserController.GetSessionAsync(System.Threading.CancellationToken)"/> and <see cref="UserController.GetMeAsync(System.Threading.CancellationToken)"/>: 204 without a cookie and nothing asked; a 200 body relayed as JSON from <see cref="Constants.Default.UserSessionUri"/> / <see cref="Constants.Default.UserSecureDataUri"/> with the cookie token as <c>Bearer</c>; a 401 relayed without a body and with the cookie left alone (refresh still needs it); an unreachable service 503. No answer may be stored by the browser, or the Back button would show a visitor who has logged out.
        /// </summary>
        [Fact]
        public async Task UserController_GetSessionAsync_GetMeAsync()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => httpRequestMessage.Headers.Authorization?.Parameter == "good-token"
                ? UserServiceJson(HttpStatusCode.OK, """{"email":"anna@example.test"}""")
                : UserServiceJson(HttpStatusCode.Unauthorized, """{"traceId":"internal"}"""));

            Assert.IsType<NoContentResult>(await UserController_Stub(userServiceStub, HttpContext_User(null)).GetSessionAsync());
            Assert.IsType<NoContentResult>(await UserController_Stub(userServiceStub, HttpContext_User(null)).GetMeAsync());
            Assert.Empty(userServiceStub.Requests);

            ContentResult contentResult_Session = Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).GetSessionAsync());
            Assert.Equal("""{"email":"anna@example.test"}""", contentResult_Session.Content);
            Assert.Equal("application/json", contentResult_Session.ContentType);
            Assert.Equal(Constants.Default.UserSessionUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);

            Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).GetMeAsync());
            Assert.Equal(Constants.Default.UserSecureDataUri, userServiceStub.Requests[^1].RequestUri?.ToString());

            DefaultHttpContext defaultHttpContext_Expired = HttpContext_User("expired-token");
            IActionResult actionResult_Expired = await UserController_Stub(userServiceStub, defaultHttpContext_Expired).GetSessionAsync();
            Assert.Equal("no-store", defaultHttpContext_Expired.Response.Headers.CacheControl.ToString());

            DefaultHttpContext defaultHttpContext_SignedOut = HttpContext_User(null);
            await UserController_Stub(userServiceStub, defaultHttpContext_SignedOut).GetMeAsync();
            Assert.Equal("no-store", defaultHttpContext_SignedOut.Response.Headers.CacheControl.ToString());

            Assert.IsType<StatusCodeResult>(actionResult_Expired);
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(actionResult_Expired));
            Assert.Null(SetCookie_UserToken(defaultHttpContext_Expired.Response));

            UserServiceStub userServiceStub_Down = new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made"));
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub_Down, HttpContext_User("good-token")).GetSessionAsync()));
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub_Down, HttpContext_User("good-token")).GetMeAsync()));
        }

        /// <summary>
        /// Tests <see cref="UserController.RefreshAsync(System.Threading.CancellationToken)"/>: 401 without a cookie and nothing asked; a renewed token replaces the cookie; an unreachable service 503 with the cookie kept; a refused refresh (401) ends the session (cookie deleted, status relayed); a 200 without a token 502 with the cookie deleted.
        /// </summary>
        [Fact]
        public async Task UserController_RefreshAsync()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => httpRequestMessage.Headers.Authorization?.Parameter == "good-token"
                ? UserServiceJson(HttpStatusCode.OK, """{"token":"renewed-token"}""")
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));

            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).RefreshAsync()));
            Assert.Empty(userServiceStub.Requests);

            DefaultHttpContext defaultHttpContext_Renewed = HttpContext_User("good-token");
            Assert.IsType<OkResult>(await UserController_Stub(userServiceStub, defaultHttpContext_Renewed).RefreshAsync());
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[^1].Method);
            Assert.Equal(Constants.Default.UserRefreshUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);
            Assert.StartsWith($"{Constants.Default.UserTokenCookieName}=renewed-token;", SetCookie_UserToken(defaultHttpContext_Renewed.Response));

            DefaultHttpContext defaultHttpContext_Down = HttpContext_User("good-token");
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made")), defaultHttpContext_Down).RefreshAsync()));
            Assert.Null(SetCookie_UserToken(defaultHttpContext_Down.Response));

            DefaultHttpContext defaultHttpContext_Refused = HttpContext_User("expired-token");
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, defaultHttpContext_Refused).RefreshAsync()));
            AssertDeleted(defaultHttpContext_Refused.Response);

            DefaultHttpContext defaultHttpContext_NoToken = HttpContext_User("good-token");
            Assert.Equal(StatusCodes.Status502BadGateway, StatusCode(await UserController_Stub(new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}")), defaultHttpContext_NoToken).RefreshAsync()));
            AssertDeleted(defaultHttpContext_NoToken.Response);
        }

        /// <summary>
        /// Tests that <see cref="UserController.RefreshAsync(System.Threading.CancellationToken)"/> ends a session only on an answer about the token: a limit (429), a failing service or gateway (500, 502, 503, 504) and the edge proxy's refusal (403, reported as 502) keep the cookie and relay the status.
        /// </summary>
        [Fact]
        public async Task UserController_RefreshAsync_KeepsCookie()
        {
            (HttpStatusCode HttpStatusCode, int StatusCode)[] statusCodes =
            [
                (HttpStatusCode.TooManyRequests, StatusCodes.Status429TooManyRequests),
                (HttpStatusCode.InternalServerError, StatusCodes.Status500InternalServerError),
                (HttpStatusCode.BadGateway, StatusCodes.Status502BadGateway),
                (HttpStatusCode.ServiceUnavailable, StatusCodes.Status503ServiceUnavailable),
                (HttpStatusCode.GatewayTimeout, StatusCodes.Status504GatewayTimeout),
                (HttpStatusCode.Forbidden, StatusCodes.Status502BadGateway)
            ];

            foreach ((HttpStatusCode httpStatusCode, int statusCode) in statusCodes)
            {
                UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(httpStatusCode));

                DefaultHttpContext defaultHttpContext = HttpContext_User("good-token");
                Assert.Equal(statusCode, StatusCode(await UserController_Stub(userServiceStub, defaultHttpContext).RefreshAsync()));
                Assert.Single(userServiceStub.Requests);
                Assert.Null(SetCookie_UserToken(defaultHttpContext.Response));
            }
        }

        /// <summary>
        /// Tests <see cref="UserController.LogoutAsync()"/>: 200 and the cookie deleted whatever the service answers - signed out, revoked, refused or unreachable; the token is presented to <see cref="Constants.Default.UserLogoutUri"/> for revocation; without a cookie nothing is asked.
        /// </summary>
        [Fact]
        public async Task UserController_LogoutAsync()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));

            DefaultHttpContext defaultHttpContext_SignedOut = HttpContext_User(null);
            Assert.IsType<OkResult>(await UserController_Stub(userServiceStub, defaultHttpContext_SignedOut).LogoutAsync());
            Assert.Empty(userServiceStub.Requests);
            AssertDeleted(defaultHttpContext_SignedOut.Response);

            DefaultHttpContext defaultHttpContext = HttpContext_User("good-token");
            Assert.IsType<OkResult>(await UserController_Stub(userServiceStub, defaultHttpContext).LogoutAsync());
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[^1].Method);
            Assert.Equal(Constants.Default.UserLogoutUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);
            AssertDeleted(defaultHttpContext.Response);

            foreach (UserServiceStub userServiceStub_Failing in new UserServiceStub[] { new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.Unauthorized)), new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made")) })
            {
                DefaultHttpContext defaultHttpContext_Failing = HttpContext_User("good-token");
                Assert.IsType<OkResult>(await UserController_Stub(userServiceStub_Failing, defaultHttpContext_Failing).LogoutAsync());
                AssertDeleted(defaultHttpContext_Failing.Response);
            }
        }

        /// <summary>
        /// Asserts that a response deletes the session cookie with the options it was written with: an expired, empty value on <c>Path=/</c> and no <c>Domain</c>.
        /// </summary>
        private static void AssertDeleted(HttpResponse httpResponse)
        {
            string? setCookie = SetCookie_UserToken(httpResponse);
            Assert.NotNull(setCookie);
            Assert.StartsWith($"{Constants.Default.UserTokenCookieName}=;", setCookie);
            Assert.Contains("expires=Thu, 01 Jan 1970", setCookie, System.StringComparison.OrdinalIgnoreCase);
            Assert.Contains("path=/", setCookie, System.StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("domain=", setCookie, System.StringComparison.OrdinalIgnoreCase);
        }
    }
}
