using DiGi.User.WebAPI.UI.Enums;
using Microsoft.AspNetCore.Http;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Query.UserSessionStateAsync"/>: only a 401 of the service ends a session; every other failure, an unreachable service included, is <see cref="UserSessionState.Unavailable"/>; without a usable cookie nothing is asked.
        /// </summary>
        [Fact]
        public async Task Query_UserSessionStateAsync()
        {
            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));
            UserServiceStubHttpClientFactory userServiceStubHttpClientFactory_Unused = new(userServiceStub_Unused);
            Assert.Equal(UserSessionState.None, await HttpContext_User(null).UserSessionStateAsync(userServiceStubHttpClientFactory_Unused));
            Assert.Equal(UserSessionState.None, await HttpContext_User(" ").UserSessionStateAsync(userServiceStubHttpClientFactory_Unused));
            Assert.Equal(UserSessionState.None, await ((HttpContext?)null).UserSessionStateAsync(userServiceStubHttpClientFactory_Unused));
            Assert.Equal(UserSessionState.Unavailable, await HttpContext_User("good-token").UserSessionStateAsync(null));
            Assert.Empty(userServiceStub_Unused.Requests);

            foreach ((HttpStatusCode httpStatusCode, UserSessionState userSessionState) in new[]
            {
                (HttpStatusCode.OK, UserSessionState.Active),
                (HttpStatusCode.Unauthorized, UserSessionState.Ended),
                (HttpStatusCode.Forbidden, UserSessionState.Unavailable),
                (HttpStatusCode.TooManyRequests, UserSessionState.Unavailable),
                (HttpStatusCode.InternalServerError, UserSessionState.Unavailable),
                (HttpStatusCode.ServiceUnavailable, UserSessionState.Unavailable)
            })
            {
                UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(httpStatusCode));
                Assert.Equal(userSessionState, await HttpContext_User("some-token").UserSessionStateAsync(new UserServiceStubHttpClientFactory(userServiceStub)));

                (HttpMethod method, System.Uri? requestUri, string? authorization, string? _) = Assert.Single(userServiceStub.Requests);
                Assert.Equal(HttpMethod.Get, method);
                Assert.Equal(Constants.Default.UserSessionUri, requestUri?.ToString());
                Assert.Equal("Bearer some-token", authorization);
            }

            UserServiceStub userServiceStub_Down = new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made"));
            Assert.Equal(UserSessionState.Unavailable, await HttpContext_User("good-token").UserSessionStateAsync(new UserServiceStubHttpClientFactory(userServiceStub_Down)));
        }
    }
}
