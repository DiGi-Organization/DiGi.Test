using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the personal access token relays of <see cref="UserController"/>: without a cookie each answers 401 and a create without a body or a revoke without an identifier 400, nothing asked either way; with a cookie the list is a GET and the create a POST of <c>{"Name","Days"}</c> to <see cref="Constants.Default.UserAccessTokensUri"/>, the revoke a DELETE of that address with <c>id</c>, each with the cookie token as <c>Bearer</c>; a parameter that carries a scope relays it as <c>{"Name","Days","Scope"}</c> and one without it keeps the body byte-identical to what the page sent before the scope choice existed, so the service applies its default either way; a success body is relayed as JSON, a refusal (409, 404) without its body, an unreachable service as 503.
        /// </summary>
        [Fact]
        public async Task UserController_AccessTokens()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => (httpRequestMessage.Method.Method, httpRequestMessage.Headers.Authorization?.Parameter) switch
            {
                ("GET", "good-token") => UserServiceJson(HttpStatusCode.OK, """[{"Name":"Claude"}]"""),
                ("POST", "good-token") => UserServiceJson(HttpStatusCode.OK, """{"Token":"digi_pat_x"}"""),
                ("POST", "full-token") => UserServiceJson(HttpStatusCode.Conflict, """{"Message":"limit"}"""),
                ("DELETE", "good-token") => UserServiceJson(HttpStatusCode.OK, """{"Message":"Token revoked."}"""),
                ("DELETE", "gone-token") => new HttpResponseMessage(HttpStatusCode.NotFound),
                _ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            });

            Guid id = Guid.Parse("5b1f3f1e-2c8a-4f53-9d7e-3a1d2c4b5e6f");
            UserAccessTokenParameter userAccessTokenParameter = new() { Name = "Claude", Days = 30 };
            UserAccessTokenRevokeParameter userAccessTokenRevokeParameter = new() { Id = id };

            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).GetAccessTokensAsync()));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).CreateAccessTokenAsync(userAccessTokenParameter)));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).RevokeAccessTokenAsync(userAccessTokenRevokeParameter)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateAccessTokenAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).RevokeAccessTokenAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).RevokeAccessTokenAsync(new UserAccessTokenRevokeParameter() { Id = Guid.Empty })));
            Assert.Empty(userServiceStub.Requests);

            ContentResult contentResult_List = Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).GetAccessTokensAsync());
            Assert.Equal("""[{"Name":"Claude"}]""", contentResult_List.Content);
            Assert.Equal(HttpMethod.Get, userServiceStub.Requests[^1].Method);
            Assert.Equal(Constants.Default.UserAccessTokensUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);

            ContentResult contentResult_Create = Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateAccessTokenAsync(userAccessTokenParameter));
            Assert.Equal("""{"Token":"digi_pat_x"}""", contentResult_Create.Content);
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[^1].Method);
            Assert.Equal(Constants.Default.UserAccessTokensUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("""{"Name":"Claude","Days":30}""", userServiceStub.Requests[^1].Body);

            // The scope the page's choice sends reaches the service ("node.read" is the value of
            // DiGi-Organization/DiGi.User.WebAPI#5's AccessTokenScope.NodeRead, whose assembly this project
            // does not reference); a parameter without one omits Scope entirely, so the relayed body is the
            // one above and the service gives the token its default scope, exactly as before the choice existed.
            UserAccessTokenParameter userAccessTokenParameter_Scope = new() { Name = "Claude", Days = 30, Scope = "node.read" };
            Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).CreateAccessTokenAsync(userAccessTokenParameter_Scope));
            Assert.Equal("""{"Name":"Claude","Days":30,"Scope":"node.read"}""", userServiceStub.Requests[^1].Body);

            Assert.Equal(StatusCodes.Status409Conflict, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("full-token")).CreateAccessTokenAsync(userAccessTokenParameter)));

            Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).RevokeAccessTokenAsync(userAccessTokenRevokeParameter));
            Assert.Equal(HttpMethod.Delete, userServiceStub.Requests[^1].Method);
            Assert.Equal($"{Constants.Default.UserAccessTokensUri}?id={id}", userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);

            Assert.Equal(StatusCodes.Status404NotFound, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("gone-token")).RevokeAccessTokenAsync(userAccessTokenRevokeParameter)));

            UserServiceStub userServiceStub_Down = new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made"));
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub_Down, HttpContext_User("good-token")).GetAccessTokensAsync()));
        }
    }
}
