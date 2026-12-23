using Microsoft.IdentityModel.Tokens;
using System;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a logged out token stays rejected after it has expired, for as long as the lifetime check still accepts it: the default clock skew lets an expired token through, so its revocation has to outlive the expiry by at least as much. Needs no database.
        /// </summary>
        [Fact]
        public async Task UserController_Logout_ExpiredWithinClockSkew()
        {
            await using UserWebAPIHost userWebAPIHost = await UserWebAPIHost.CreateAsync(new UserWebAPISessionsValidFromProvider());

            DateTime utcNow = DateTime.UtcNow;
            SecurityTokenDescriptor securityTokenDescriptor = new()
            {
                Subject = new ClaimsIdentity([new Claim(ClaimTypes.Email, "xunit.expired@example.com"), new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))]),
                IssuedAt = utcNow.AddHours(-1),
                NotBefore = utcNow.AddHours(-1),
                Expires = utcNow.AddMinutes(-1),
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(userWebAPIHost.SecurityKeyManager.GetActive()!.GetBytes()), SecurityAlgorithms.HmacSha256Signature)
            };

            JwtSecurityTokenHandler jwtSecurityTokenHandler = new();
            SetBearer(userWebAPIHost.HttpClient, jwtSecurityTokenHandler.WriteToken(jwtSecurityTokenHandler.CreateToken(securityTokenDescriptor)));

            // The precondition: the token is past its expiry and the pipeline still accepts it.
            using HttpResponseMessage httpResponseMessage_SessionBefore = await userWebAPIHost.HttpClient.GetAsync("user/session");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_SessionBefore.StatusCode);

            using HttpResponseMessage httpResponseMessage_Logout = await userWebAPIHost.HttpClient.PostAsync("user/logout", EmptyJsonContent());
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Logout.StatusCode);

            using HttpResponseMessage httpResponseMessage_SessionAfter = await userWebAPIHost.HttpClient.GetAsync("user/session");
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_SessionAfter.StatusCode);
        }
    }
}
