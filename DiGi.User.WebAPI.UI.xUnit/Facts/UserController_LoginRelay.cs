using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests what the relay sends as the client's address (DiGi-Organization/DiGi.User.WebAPI#6): the address of the browser whose connection it accepted, so the service counts per client and not per web server; an address the browser itself put in <c>CF-Connecting-IP</c> is replaced rather than kept or appended to, so a forged value stops here; and the first entry of <c>X-Forwarded-For</c> - what our proxy recorded for the browser - is sent when there is one. Two users behind the same relay each pass on the address of their own browser.
        /// </summary>
        [Fact]
        public async Task UserController_Login_ClientAddress()
        {
            UserServiceStub userServiceStub = new((request, body) => UserServiceJson(HttpStatusCode.OK, "{\"Token\":\"T\"}"));
            DefaultHttpContext defaultHttpContext = HttpContext_User(null);
            defaultHttpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");

            IActionResult actionResult = await UserController_Stub(userServiceStub, defaultHttpContext).LoginAsync(new UserLoginParameter { Email = "anna@example.test", Password = "secret" });
            Assert.Equal(200, StatusCode(actionResult));
            Assert.Equal("203.0.113.7", Assert.Single(userServiceStub.ClientAddresses));

            // A value the browser sent in CF-Connecting-IP is replaced with the address of the connection the
            // relay accepted, never kept and never appended to.
            UserServiceStub userServiceStub_Forged = new((request, body) => UserServiceJson(HttpStatusCode.OK, "{\"Token\":\"T\"}"));
            DefaultHttpContext defaultHttpContext_Forged = HttpContext_User(null);
            defaultHttpContext_Forged.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
            defaultHttpContext_Forged.Request.Headers["CF-Connecting-IP"] = "198.51.100.9";

            Assert.Equal(200, StatusCode(await UserController_Stub(userServiceStub_Forged, defaultHttpContext_Forged).LoginAsync(new UserLoginParameter { Email = "anna@example.test", Password = "secret" })));
            Assert.Equal("203.0.113.7", Assert.Single(userServiceStub_Forged.ClientAddresses));

            // What our proxy recorded for the browser - the first entry of X-Forwarded-For - is what travels on,
            // so two users behind the same relay are counted apart rather than together.
            foreach (string address in new string[] { "198.51.100.9", "198.51.100.10" })
            {
                UserServiceStub userServiceStub_Forwarded = new((request, body) => UserServiceJson(HttpStatusCode.OK, "{\"Token\":\"T\"}"));
                DefaultHttpContext defaultHttpContext_Forwarded = HttpContext_User(null);
                defaultHttpContext_Forwarded.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
                defaultHttpContext_Forwarded.Request.Headers["X-Forwarded-For"] = $"{address}, 192.0.2.10";

                Assert.Equal(200, StatusCode(await UserController_Stub(userServiceStub_Forwarded, defaultHttpContext_Forwarded).LoginAsync(new UserLoginParameter { Email = $"{address}@example.test", Password = "secret" })));
                Assert.Equal(address, Assert.Single(userServiceStub_Forwarded.ClientAddresses));
            }
        }

        /// <summary>
        /// Tests that a <c>429</c> of the service reaches the browser with its status and its <c>Retry-After</c> unchanged - for either limit, since each names its own wait - and that the relay reports no success of its own: a <c>429</c> is a <c>429</c> here too, with the wait the service gave, so the page can count it down instead of guessing a number (DiGi-Organization/DiGi.User.WebAPI#6).
        /// </summary>
        [Fact]
        public async Task UserController_Login_TooManyAttempts()
        {
            foreach (string retryAfter in new string[] { "9", "300" })
            {
                UserServiceStub userServiceStub = new((request, body) =>
                {
                    HttpResponseMessage httpResponseMessage = UserServiceJson(HttpStatusCode.TooManyRequests, string.Empty);
                    httpResponseMessage.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
                    return httpResponseMessage;
                });

                DefaultHttpContext defaultHttpContext = HttpContext_User(null);
                IActionResult actionResult = await UserController_Stub(userServiceStub, defaultHttpContext).LoginAsync(new UserLoginParameter { Email = "anna@example.test", Password = "wrong" });

                Assert.Equal(429, StatusCode(actionResult));
                Assert.Equal(retryAfter, defaultHttpContext.Response.Headers["Retry-After"].ToString());
                Assert.Null(SetCookie_UserToken(defaultHttpContext.Response));
            }

            // A correct password during the limit is forwarded exactly as the service answered it: the relay
            // validates nothing itself and reports no success of its own - the service's 429 is the page's 429.
            UserServiceStub userServiceStub_Correct = new((request, body) =>
            {
                HttpResponseMessage httpResponseMessage = UserServiceJson(HttpStatusCode.TooManyRequests, string.Empty);
                httpResponseMessage.Headers.TryAddWithoutValidation("Retry-After", "60");
                return httpResponseMessage;
            });

            DefaultHttpContext defaultHttpContext_Correct = HttpContext_User(null);
            IActionResult actionResult_Correct = await UserController_Stub(userServiceStub_Correct, defaultHttpContext_Correct).LoginAsync(new UserLoginParameter { Email = "anna@example.test", Password = "the-correct-password" });

            Assert.Equal(429, StatusCode(actionResult_Correct));
            Assert.Equal("60", defaultHttpContext_Correct.Response.Headers["Retry-After"].ToString());
            Assert.Null(SetCookie_UserToken(defaultHttpContext_Correct.Response));
        }
    }
}
