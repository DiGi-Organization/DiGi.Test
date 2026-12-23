using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the password change relay on success (DiGi-Organization/DiGi.User.WebAPI.UI#7): one <c>POST user/password/change</c> with the session token of the cookie, both passwords, the access-token choice and the browser's address; the token the service answers replaces the cookie and no body reaches the page.
        /// </summary>
        [Fact]
        public async Task UserController_ChangePassword_Success()
        {
            UserServiceStub userServiceStub = new((request, body) => UserServiceJson(HttpStatusCode.OK, """{"token":"new-token"}"""));
            DefaultHttpContext defaultHttpContext = HttpContext_User("old-token");
            defaultHttpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");

            IActionResult actionResult = await UserController_Stub(userServiceStub, defaultHttpContext).ChangePasswordAsync(UserPasswordParameter_Test(null));

            Assert.IsType<OkResult>(actionResult);
            (HttpMethod Method, Uri? RequestUri, string? Authorization, string? Body) request = Assert.Single(userServiceStub.Requests);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(Constants.Default.UserPasswordChangeUri, request.RequestUri?.ToString());
            Assert.Equal("Bearer old-token", request.Authorization);
            Assert.Equal("203.0.113.7", Assert.Single(userServiceStub.ClientAddresses));

            using JsonDocument jsonDocument = JsonDocument.Parse(request.Body!);
            Assert.Equal("the-current-password", jsonDocument.RootElement.GetProperty("CurrentPassword").GetString());
            Assert.Equal("the-new-password-1", jsonDocument.RootElement.GetProperty("NewPassword").GetString());

            string? setCookie = SetCookie_UserToken(defaultHttpContext.Response);
            Assert.NotNull(setCookie);
            Assert.StartsWith($"{Constants.Default.UserTokenCookieName}=new-token;", setCookie);
            Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Tests that the choice about the personal access tokens reaches the service as the page sent it: ended, kept, and not sent at all, which the service takes as ended.
        /// </summary>
        [Fact]
        public async Task UserController_ChangePassword_AccessTokenChoice()
        {
            foreach (bool? endAccessTokens in new bool?[] { true, false, null })
            {
                UserServiceStub userServiceStub = new((request, body) => UserServiceJson(HttpStatusCode.OK, """{"token":"new-token"}"""));

                Assert.IsType<OkResult>(await UserController_Stub(userServiceStub, HttpContext_User("old-token")).ChangePasswordAsync(UserPasswordParameter_Test(endAccessTokens)));

                using JsonDocument jsonDocument = JsonDocument.Parse(Assert.Single(userServiceStub.Requests).Body!);
                JsonElement jsonElement = jsonDocument.RootElement.GetProperty("EndAccessTokens");
                Assert.Equal(endAccessTokens, jsonElement.ValueKind == JsonValueKind.Null ? null : jsonElement.GetBoolean());
            }
        }

        /// <summary>
        /// Tests the two meanings of the service's 401: a session <c>user/session</c> still accepts makes it a wrong current password, answered as 400 with a <c>Message</c> so the page does not sign the visitor out; a refused session stays 401; a session that cannot be checked is 503. None of them touches the cookie.
        /// </summary>
        [Fact]
        public async Task UserController_ChangePassword_Unauthorized()
        {
            foreach ((HttpStatusCode? httpStatusCode_Session, int statusCode_Expected) in new (HttpStatusCode?, int)[]
            {
                (HttpStatusCode.OK, 400),
                (HttpStatusCode.Unauthorized, 401),
                (HttpStatusCode.ServiceUnavailable, 503),
                (null, 503)
            })
            {
                UserServiceStub userServiceStub = new((request, body) =>
                {
                    if (request.Method == HttpMethod.Post)
                    {
                        return UserServiceJson(HttpStatusCode.Unauthorized, string.Empty);
                    }

                    return httpStatusCode_Session is HttpStatusCode httpStatusCode ? UserServiceJson(httpStatusCode, "{}") : throw new HttpRequestException("Unreachable.");
                });

                DefaultHttpContext defaultHttpContext = HttpContext_User("good-token");
                IActionResult actionResult = await UserController_Stub(userServiceStub, defaultHttpContext).ChangePasswordAsync(UserPasswordParameter_Test(true));

                Assert.Equal(statusCode_Expected, StatusCode(actionResult));
                Assert.Null(SetCookie_UserToken(defaultHttpContext.Response));
                Assert.Equal(2, userServiceStub.Requests.Count);
                Assert.Equal(Constants.Default.UserSessionUri, userServiceStub.Requests[1].RequestUri?.ToString());
                Assert.Equal("Bearer good-token", userServiceStub.Requests[1].Authorization);

                if (statusCode_Expected == 400)
                {
                    Assert.Equal("The current password is not correct.", Message(actionResult));
                }
            }
        }

        /// <summary>
        /// Tests that every other refusal reaches the page and leaves the cookie as it is: a refused new password keeps only the service's <c>Message</c>, a 429 keeps its <c>Retry-After</c>, an answer that is none of the service's is 502 and no answer is 503.
        /// </summary>
        [Fact]
        public async Task UserController_ChangePassword_Refused()
        {
            UserServiceStub userServiceStub_Password = new((request, body) => UserServiceJson(HttpStatusCode.BadRequest, """{"message":"The new password is too short.","traceId":"abc"}"""));
            DefaultHttpContext defaultHttpContext_Password = HttpContext_User("good-token");

            IActionResult actionResult_Password = await UserController_Stub(userServiceStub_Password, defaultHttpContext_Password).ChangePasswordAsync(UserPasswordParameter_Test(true));

            Assert.Equal(400, StatusCode(actionResult_Password));
            Assert.Equal("The new password is too short.", Message(actionResult_Password));
            Assert.DoesNotContain("traceId", JsonSerializer.Serialize(Assert.IsType<BadRequestObjectResult>(actionResult_Password).Value), StringComparison.OrdinalIgnoreCase);
            Assert.Null(SetCookie_UserToken(defaultHttpContext_Password.Response));

            foreach ((HttpStatusCode httpStatusCode, string json, int statusCode_Expected) in new (HttpStatusCode, string, int)[]
            {
                (HttpStatusCode.TooManyRequests, string.Empty, 429),
                (HttpStatusCode.ServiceUnavailable, string.Empty, 503),
                (HttpStatusCode.InternalServerError, string.Empty, 500),
                (HttpStatusCode.NotFound, string.Empty, 404),
                (HttpStatusCode.Forbidden, "error code: 1000", 502),
                (HttpStatusCode.OK, "{}", 502)
            })
            {
                UserServiceStub userServiceStub = new((request, body) =>
                {
                    HttpResponseMessage httpResponseMessage = UserServiceJson(httpStatusCode, json);
                    httpResponseMessage.Headers.TryAddWithoutValidation("Retry-After", "42");
                    return httpResponseMessage;
                });

                DefaultHttpContext defaultHttpContext = HttpContext_User("good-token");
                IActionResult actionResult = await UserController_Stub(userServiceStub, defaultHttpContext).ChangePasswordAsync(UserPasswordParameter_Test(true));

                Assert.Equal(statusCode_Expected, StatusCode(actionResult));
                Assert.Equal(statusCode_Expected == 429 ? "42" : string.Empty, defaultHttpContext.Response.Headers["Retry-After"].ToString());
                Assert.Null(SetCookie_UserToken(defaultHttpContext.Response));
                Assert.Single(userServiceStub.Requests);
            }

            UserServiceStub userServiceStub_Unreachable = new((request, body) => throw new HttpRequestException("Unreachable."));
            DefaultHttpContext defaultHttpContext_Unreachable = HttpContext_User("good-token");

            Assert.Equal(503, StatusCode(await UserController_Stub(userServiceStub_Unreachable, defaultHttpContext_Unreachable).ChangePasswordAsync(UserPasswordParameter_Test(true))));
            Assert.Null(SetCookie_UserToken(defaultHttpContext_Unreachable.Response));
        }

        /// <summary>
        /// Tests what the relay refuses on its own, without asking the service: a request that is not JSON, one without a session cookie, and one without both passwords.
        /// </summary>
        [Fact]
        public async Task UserController_ChangePassword_NotRelayed()
        {
            UserServiceStub userServiceStub = new((request, body) => UserServiceJson(HttpStatusCode.OK, """{"token":"new-token"}"""));

            DefaultHttpContext defaultHttpContext_Form = HttpContext_User("good-token");
            defaultHttpContext_Form.Request.ContentType = "application/x-www-form-urlencoded";
            Assert.Equal(415, StatusCode(await UserController_Stub(userServiceStub, defaultHttpContext_Form).ChangePasswordAsync(UserPasswordParameter_Test(true))));

            Assert.Equal(401, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).ChangePasswordAsync(UserPasswordParameter_Test(true))));

            foreach (UserPasswordParameter? userPasswordParameter in new UserPasswordParameter?[]
            {
                null,
                new() { NewPassword = "the-new-password-1" },
                new() { CurrentPassword = "the-current-password", NewPassword = string.Empty }
            })
            {
                Assert.Equal(400, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).ChangePasswordAsync(userPasswordParameter)));
            }

            Assert.Empty(userServiceStub.Requests);
        }

        /// <summary>
        /// Creates the body the settings page posts, with the given access-token choice.
        /// </summary>
        private static UserPasswordParameter UserPasswordParameter_Test(bool? endAccessTokens)
        {
            return new UserPasswordParameter { CurrentPassword = "the-current-password", NewPassword = "the-new-password-1", EndAccessTokens = endAccessTokens };
        }

        /// <summary>
        /// Gets the <c>Message</c> of a refusal the relay answers with a body.
        /// </summary>
        private static string? Message(IActionResult actionResult)
        {
            BadRequestObjectResult badRequestObjectResult = Assert.IsType<BadRequestObjectResult>(actionResult);

            return JsonSerializer.SerializeToElement(badRequestObjectResult.Value).GetProperty("Message").GetString();
        }
    }
}
