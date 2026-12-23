using System;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a refresh never makes a session fresh: the new token and <c>user/session</c> carry the first sign-in time, and a token from before the time was recorded stays without one. Needs no database, as neither route reads one.
        /// </summary>
        [Fact]
        public async Task UserController_Refresh_KeepsAuthTime()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(new UserWebAPISessionsValidFromProvider());

            DateTimeOffset authenticatedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-3).ToUnixTimeSeconds());
            SetBearer(userWebAPIHost.HttpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.fresh@example.com", authenticatedAt)!);
            Assert.Equal(authenticatedAt, await AuthTimeAsync());

            for (int i = 0; i < 2; i++)
            {
                await RefreshAsync();
                Assert.Equal(authenticatedAt, await AuthTimeAsync());
            }

            SetBearer(userWebAPIHost.HttpClient, userWebAPIHost.SecurityKeyManager.TokenString("xunit.fresh@example.com")!);
            Assert.Null(await AuthTimeAsync());
            await RefreshAsync();
            Assert.Null(await AuthTimeAsync());

            async Task RefreshAsync()
            {
                using HttpResponseMessage httpResponseMessage = await userWebAPIHost.HttpClient.PostAsync("user/session/refresh", EmptyJsonContent());
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                SetBearer(userWebAPIHost.HttpClient, (await TokenFromResponseAsync(httpResponseMessage))!);
            }

            async Task<DateTimeOffset?> AuthTimeAsync()
            {
                JsonObject jsonObject = JsonNode.Parse(await userWebAPIHost.HttpClient.GetStringAsync("user/session"))!.AsObject();
                Assert.True(jsonObject.TryGetPropertyValue("authTime", out JsonNode? jsonNode) || jsonObject.TryGetPropertyValue("AuthTime", out jsonNode));
                return jsonNode?.GetValue<DateTimeOffset>();
            }
        }
    }
}
