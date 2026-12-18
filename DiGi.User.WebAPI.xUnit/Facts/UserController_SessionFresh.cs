using System;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Query.IsSessionFresh(ClaimsPrincipal?, int, DateTimeOffset?)"/>: a sign-in up to the limit is fresh, one past it is not; a missing, unreadable, negative, overflowing or future time is never fresh; and the renamed form of the claim is read too.
        /// </summary>
        [Fact]
        public void Query_IsSessionFresh()
        {
            DateTimeOffset now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

            Assert.True(Principal(JwtRegisteredClaimNames.AuthTime, Seconds(now)).IsSessionFresh(60, now));
            Assert.True(Principal(JwtRegisteredClaimNames.AuthTime, Seconds(now.AddMinutes(-60))).IsSessionFresh(60, now));
            Assert.False(Principal(JwtRegisteredClaimNames.AuthTime, Seconds(now.AddMinutes(-60).AddSeconds(-1))).IsSessionFresh(60, now));
            Assert.False(Principal(JwtRegisteredClaimNames.AuthTime, Seconds(now.AddSeconds(1))).IsSessionFresh(60, now));
            Assert.True(Principal(ClaimTypes.AuthenticationInstant, Seconds(now)).IsSessionFresh(60, now));

            Assert.False(((ClaimsPrincipal?)null).IsSessionFresh(60, now));
            Assert.False(new ClaimsPrincipal(new ClaimsIdentity()).IsSessionFresh(60, now));
            foreach (string value in new string[] { string.Empty, "now", "-1", "1.5", "99999999999999999999", long.MaxValue.ToString(CultureInfo.InvariantCulture) })
            {
                Assert.False(Principal(JwtRegisteredClaimNames.AuthTime, value).IsSessionFresh(60, now));
            }

            static ClaimsPrincipal Principal(string type, string value)
            {
                return new ClaimsPrincipal(new ClaimsIdentity([new Claim(type, value)]));
            }

            static string Seconds(DateTimeOffset dateTimeOffset)
            {
                return dateTimeOffset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Tests that a refresh never makes a session fresh: the new token and <c>user/session</c> carry the first sign-in time, and a token from before the time was recorded stays without one. Needs no database, as neither route reads one.
        /// </summary>
        [Fact]
        public async Task UserController_Refresh_KeepsAuthTime()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync();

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
