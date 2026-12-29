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
        /// Tests the assistant setting relays of <see cref="UserController"/>: nothing is asked without a cookie (401) or a body (400); the read is a GET and the change a POST of <c>{"Key","Value"}</c> to <see cref="Constants.Default.UserAssistantSettingsUri"/>, a null value included (it resets the setting); a refusal is relayed without its body, an unreachable service as 503.
        /// </summary>
        [Fact]
        public async Task UserController_AssistantSettings()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => httpRequestMessage.Headers.Authorization?.Parameter == "good-token"
                ? UserServiceJson(HttpStatusCode.OK, """{"Settings":[],"Usage":[]}""")
                : UserServiceJson(HttpStatusCode.BadRequest, """{"Message":"out of range"}"""));

            AssistantSettingParameter assistantSettingParameter = new() { Key = "assistant.dailyMessages", Value = 5 };

            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).GetAssistantSettingsAsync()));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User(null)).SetAssistantSettingAsync(assistantSettingParameter)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetAssistantSettingAsync(null)));
            Assert.Empty(userServiceStub.Requests);

            ContentResult contentResult = Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).GetAssistantSettingsAsync());
            Assert.Equal("""{"Settings":[],"Usage":[]}""", contentResult.Content);
            Assert.Equal(HttpMethod.Get, userServiceStub.Requests[^1].Method);
            Assert.Equal(Constants.Default.UserAssistantSettingsUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[^1].Authorization);

            Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetAssistantSettingAsync(assistantSettingParameter));
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[^1].Method);
            Assert.Equal(Constants.Default.UserAssistantSettingsUri, userServiceStub.Requests[^1].RequestUri?.ToString());
            Assert.Equal("""{"Key":"assistant.dailyMessages","Value":5}""", userServiceStub.Requests[^1].Body);

            Assert.IsType<ContentResult>(await UserController_Stub(userServiceStub, HttpContext_User("good-token")).SetAssistantSettingAsync(new AssistantSettingParameter() { Key = "assistant.dailyMessages" }));
            Assert.Equal("""{"Key":"assistant.dailyMessages","Value":null}""", userServiceStub.Requests[^1].Body);

            StatusCodeResult statusCodeResult = Assert.IsType<StatusCodeResult>(await UserController_Stub(userServiceStub, HttpContext_User("other-token")).SetAssistantSettingAsync(assistantSettingParameter));
            Assert.Equal(StatusCodes.Status400BadRequest, statusCodeResult.StatusCode);

            UserServiceStub userServiceStub_Down = new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made"));
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await UserController_Stub(userServiceStub_Down, HttpContext_User("good-token")).GetAssistantSettingsAsync()));
        }
    }
}
