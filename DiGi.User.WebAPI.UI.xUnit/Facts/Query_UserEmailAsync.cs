using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Query.UserEmailAsync(Microsoft.AspNetCore.Http.HttpContext?, IHttpClientFactory?, CancellationToken)"/> for a signed-in visitor: the session email is returned, asked of <see cref="Constants.Default.UserSessionUri"/> with the cookie token as <c>Bearer</c>, through the named client <see cref="Constants.Default.HttpClientName"/>.
        /// </summary>
        [Fact]
        public async Task Query_UserEmailAsync_SignedIn()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => httpRequestMessage.Headers.Authorization?.Parameter == "good-token"
                ? UserServiceJson(HttpStatusCode.OK, """{"email":"anna@example.test","jti":"x"}""")
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
            UserServiceStubHttpClientFactory userServiceStubHttpClientFactory = new(userServiceStub);

            string? email = await HttpContext_User("good-token").UserEmailAsync(userServiceStubHttpClientFactory);

            Assert.Equal("anna@example.test", email);
            Assert.Single(userServiceStub.Requests);
            Assert.Equal(HttpMethod.Get, userServiceStub.Requests[0].Method);
            Assert.Equal(Constants.Default.UserSessionUri, userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[0].Authorization);
            Assert.Equal([Constants.Default.HttpClientName], userServiceStubHttpClientFactory.Names);
        }

        /// <summary>
        /// Tests <see cref="Query.UserEmailAsync(Microsoft.AspNetCore.Http.HttpContext?, IHttpClientFactory?, CancellationToken)"/> without a session cookie, and with null inputs: null, and the service is never asked.
        /// </summary>
        [Fact]
        public async Task Query_UserEmailAsync_NoCookie()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"email":"anna@example.test"}"""));
            UserServiceStubHttpClientFactory userServiceStubHttpClientFactory = new(userServiceStub);

            Assert.Null(await HttpContext_User(null).UserEmailAsync(userServiceStubHttpClientFactory));
            Assert.Null(await HttpContext_User(" ").UserEmailAsync(userServiceStubHttpClientFactory));
            Assert.Null(await ((Microsoft.AspNetCore.Http.HttpContext?)null).UserEmailAsync(userServiceStubHttpClientFactory));
            Assert.Null(await HttpContext_User("good-token").UserEmailAsync(null));
            Assert.Empty(userServiceStub.Requests);
        }

        /// <summary>
        /// Tests <see cref="Query.UserEmailAsync(Microsoft.AspNetCore.Http.HttpContext?, IHttpClientFactory?, CancellationToken)"/> for an expired or revoked session: the service's 401 answers null (not signed in).
        /// <para>Also a 500 from the service, and a 200 whose body carries no email, an empty email or is not JSON: every unconfirmed session is null.</para>
        /// </summary>
        [Fact]
        public async Task Query_UserEmailAsync_Expired()
        {
            Assert.Null(await HttpContext_User("expired-token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.Unauthorized)))));
            Assert.Null(await HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.InternalServerError)))));
            Assert.Null(await HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"jti":"x"}""")))));
            Assert.Null(await HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"email":""}""")))));
            Assert.Null(await HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"email":42}""")))));
            Assert.Null(await HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "not json")))));
            Assert.Null(await HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "[]")))));
        }

        /// <summary>
        /// Tests <see cref="Query.UserEmailAsync(Microsoft.AspNetCore.Http.HttpContext?, IHttpClientFactory?, CancellationToken)"/> when the user service is down: unreachable (<see cref="HttpRequestException"/>) or timing out (a <see cref="TaskCanceledException"/> nobody requested) answers null - fail closed, never an exception to the host.
        /// </summary>
        [Fact]
        public async Task Query_UserEmailAsync_ServiceDown()
        {
            Assert.Null(await HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made")))));
            Assert.Null(await HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(new((httpRequestMessage, body) => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout")))));
        }

        /// <summary>
        /// Tests <see cref="Query.UserEmailAsync(Microsoft.AspNetCore.Http.HttpContext?, IHttpClientFactory?, CancellationToken)"/> with a cancellation requested by the caller: rethrown, not reported as "not signed in".
        /// </summary>
        [Fact]
        public async Task Query_UserEmailAsync_Cancelled()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            cancellationTokenSource.Cancel();

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"email":"anna@example.test"}"""));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HttpContext_User("token").UserEmailAsync(new UserServiceStubHttpClientFactory(userServiceStub), cancellationTokenSource.Token));
        }
    }
}
