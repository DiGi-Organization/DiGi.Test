using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests through the real MVC pipeline (<c>UseTestServer</c>) that every POST action of <see cref="UserController"/> accepts JSON only - the CSRF defence that stands in for an antiforgery token (Coding - AI Assistant, section 3.5).
        /// <para>The three content types an HTML form can send (<c>application/x-www-form-urlencoded</c>, <c>multipart/form-data</c>, <c>text/plain</c>) and a request with no content type at all answer 415, never reach the user service and never touch the cookie. <c>[Consumes]</c> alone lets the last one through (for <c>login</c> as an empty body bound to null), which is why every POST action checks the content type itself.</para>
        /// <para>With <c>application/json</c> each action runs: <c>login</c> signs in (200, cookie written), <c>session/refresh</c> without a cookie answers 401, <c>logout</c> answers 200 and deletes the cookie, <c>settings</c> with a cookie relays the change (200).</para>
        /// </summary>
        [Fact]
        public async Task UserController_JsonOnly()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"token":"issued-token"}"""));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(UserController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();

            const string json_Login = """{"Email":"anna@example.test","Password":"secret"}""";

            foreach (string path in new string[] { "user/login", "user/session/refresh", "user/logout", "user/settings", "user/password/change", "user/accesstokens", "user/accesstokens/revoke", "user/models", "user/models/update", "user/models/default", "user/models/remove", "user/assistant/settings" })
            {
                foreach (HttpContent? httpContent in HttpContents_Form())
                {
                    using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, path) { Content = httpContent };
                    httpRequestMessage.Headers.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

                    using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);

                    string contentType = httpContent?.Headers.ContentType?.MediaType ?? "(none)";
                    Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.UnsupportedMediaType, $"POST {path} with {contentType} answered {(int)httpResponseMessage.StatusCode}, not 415.");
                    Assert.False(httpResponseMessage.Headers.Contains("Set-Cookie"), $"POST {path} with {contentType} touched the cookie.");
                }
            }

            Assert.Empty(userServiceStub.Requests);

            using HttpResponseMessage httpResponseMessage_Login = await httpClient.PostAsync("user/login", new StringContent(json_Login, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Login.StatusCode);
            Assert.StartsWith($"{Constants.Default.UserTokenCookieName}=issued-token;", httpResponseMessage_Login.Headers.GetValues("Set-Cookie").Single());

            using HttpResponseMessage httpResponseMessage_Refresh = await httpClient.PostAsync("user/session/refresh", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Refresh.StatusCode);

            using HttpRequestMessage httpRequestMessage_Logout = new(HttpMethod.Post, "user/logout") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            httpRequestMessage_Logout.Headers.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");
            using HttpResponseMessage httpResponseMessage_Logout = await httpClient.SendAsync(httpRequestMessage_Logout);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Logout.StatusCode);
            Assert.StartsWith($"{Constants.Default.UserTokenCookieName}=;", httpResponseMessage_Logout.Headers.GetValues("Set-Cookie").Single());

            using HttpRequestMessage httpRequestMessage_Settings = new(HttpMethod.Post, "user/settings") { Content = new StringContent("""{"FirstName":"Anna","LastName":"Nowak"}""", Encoding.UTF8, "application/json") };
            httpRequestMessage_Settings.Headers.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");
            using HttpResponseMessage httpResponseMessage_Settings = await httpClient.SendAsync(httpRequestMessage_Settings);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Settings.StatusCode);
            Assert.Equal(Constants.Default.UserSettingsUri, userServiceStub.Requests[^1].RequestUri?.ToString());

            await webApplication.StopAsync();
        }

        /// <summary>
        /// Creates the bodies a cross-site HTML form can send, plus no body at all (no <c>Content-Type</c>).
        /// </summary>
        private static List<HttpContent?> HttpContents_Form()
        {
            MultipartFormDataContent multipartFormDataContent = new()
            {
                { new StringContent("anna@example.test"), "Email" },
                { new StringContent("secret"), "Password" }
            };

            return
            [
                new FormUrlEncodedContent([new KeyValuePair<string, string>("Email", "anna@example.test"), new KeyValuePair<string, string>("Password", "secret")]),
                multipartFormDataContent,
                new StringContent("""{"Email":"anna@example.test","Password":"secret"}""", Encoding.UTF8, "text/plain"),
                null
            ];
        }
    }
}
