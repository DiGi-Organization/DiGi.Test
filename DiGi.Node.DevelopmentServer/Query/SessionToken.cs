using DiGi.Node.DevelopmentServer.Classes;
using Microsoft.IdentityModel.Tokens;
using System;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace DiGi.Node.DevelopmentServer
{
    public static partial class Query
    {
        /// <summary>
        /// Gets a session of the account that has just signed in, valid for five minutes.
        /// </summary>
        /// <param name="developmentServerState">The state that holds the key.</param>
        /// <returns>The token for the Authorization header.</returns>
        public static string SessionToken(DevelopmentServerState developmentServerState)
        {
            Claim[] claims =
            [
                new(ClaimTypes.Email, Constants.Default.Email),
                new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
                new(JwtRegisteredClaimNames.AuthTime, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            ];

            JwtSecurityTokenHandler jwtSecurityTokenHandler = new();
            return jwtSecurityTokenHandler.WriteToken(jwtSecurityTokenHandler.CreateToken(new SecurityTokenDescriptor()
            {
                Subject = new ClaimsIdentity(claims),
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.ASCII.GetBytes(developmentServerState.SessionKey)), SecurityAlgorithms.HmacSha256Signature),
            }));
        }
    }
}
