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
        /// Tests what the relay sends as the client's address (DiGi-Organization/DiGi.User.WebAPI#6, DiGi-Organization/DiGi.User.WebAPI.UI#18): it travels in <c>X-DiGi-Client-IP</c> and never in <c>CF-Connecting-IP</c>, which Cloudflare refuses on a request that already carries it. The address is the <c>CF-Connecting-IP</c> the relay's host received - set by Cloudflare - or the connection's address without one, so the service counts per client and not per web server. <c>X-Forwarded-For</c> is ignored, since Cloudflare appends to a value the browser sent, and a browser's own <c>X-DiGi-Client-IP</c> is replaced, not passed on. Two users behind the same relay each pass on the address of their own browser.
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
            Assert.Null(Assert.Single(userServiceStub.CloudflareAddresses));

            // Behind Cloudflare the connection is the reverse proxy's, and the CF-Connecting-IP received names the
            // browser. A forged X-Forwarded-For and a browser's own X-DiGi-Client-IP change nothing, and the
            // CF-Connecting-IP is never sent on.
            foreach (string address in new string[] { "198.51.100.9", "198.51.100.10" })
            {
                UserServiceStub userServiceStub_Proxied = new((request, body) => UserServiceJson(HttpStatusCode.OK, "{\"Token\":\"T\"}"));
                DefaultHttpContext defaultHttpContext_Proxied = HttpContext_User(null);
                defaultHttpContext_Proxied.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
                defaultHttpContext_Proxied.Request.Headers["CF-Connecting-IP"] = address;
                defaultHttpContext_Proxied.Request.Headers["X-Forwarded-For"] = "192.0.2.99, 172.70.0.1";
                defaultHttpContext_Proxied.Request.Headers["X-DiGi-Client-IP"] = "192.0.2.98";

                Assert.Equal(200, StatusCode(await UserController_Stub(userServiceStub_Proxied, defaultHttpContext_Proxied).LoginAsync(new UserLoginParameter { Email = $"{address}@example.test", Password = "secret" })));
                Assert.Equal(address, Assert.Single(userServiceStub_Proxied.ClientAddresses));
                Assert.Null(Assert.Single(userServiceStub_Proxied.CloudflareAddresses));
            }

            // A CF-Connecting-IP that names no address falls back to the connection.
            UserServiceStub userServiceStub_Invalid = new((request, body) => UserServiceJson(HttpStatusCode.OK, "{\"Token\":\"T\"}"));
            DefaultHttpContext defaultHttpContext_Invalid = HttpContext_User(null);
            defaultHttpContext_Invalid.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.7");
            defaultHttpContext_Invalid.Request.Headers["CF-Connecting-IP"] = "not-an-address";

            Assert.Equal(200, StatusCode(await UserController_Stub(userServiceStub_Invalid, defaultHttpContext_Invalid).LoginAsync(new UserLoginParameter { Email = "anna@example.test", Password = "secret" })));
            Assert.Equal("203.0.113.7", Assert.Single(userServiceStub_Invalid.ClientAddresses));
        }

        /// <summary>
        /// Tests that a <c>403</c> on <c>user/login</c> - never one of the service's answers, but Cloudflare refusing the relay's request before the service saw it - reaches the browser as <c>502</c>, so the page reports an outage instead of a refused password (DiGi-Organization/DiGi.User.WebAPI.UI#18), while the service's own <c>401</c> is still passed on as it stands.
        /// </summary>
        [Fact]
        public async Task UserController_Login_EdgeRefusal()
        {
            UserServiceStub userServiceStub = new((request, body) => UserServiceJson(HttpStatusCode.Forbidden, "error code: 1000"));
            DefaultHttpContext defaultHttpContext = HttpContext_User(null);

            Assert.Equal(502, StatusCode(await UserController_Stub(userServiceStub, defaultHttpContext).LoginAsync(new UserLoginParameter { Email = "anna@example.test", Password = "secret" })));
            Assert.Null(SetCookie_UserToken(defaultHttpContext.Response));

            UserServiceStub userServiceStub_Refused = new((request, body) => UserServiceJson(HttpStatusCode.Unauthorized, string.Empty));
            Assert.Equal(401, StatusCode(await UserController_Stub(userServiceStub_Refused, HttpContext_User(null)).LoginAsync(new UserLoginParameter { Email = "anna@example.test", Password = "wrong" })));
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
