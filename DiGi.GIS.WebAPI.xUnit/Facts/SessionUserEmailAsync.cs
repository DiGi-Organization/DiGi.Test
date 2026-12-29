using System;
using System.Collections.Generic;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DiGi.WebAPI.Classes;
using Microsoft.IdentityModel.Tokens;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A token minted the way the user extension mints one - the shape the GIS in-action validator must accept:
        /// an <c>email</c> and a <c>jti</c> claim and its issue time, signed HMAC-SHA256 with a key the manager holds.
        /// <para><paramref name="issuedAt"/> sets the issue time and <paramref name="authenticatedAt"/> adds <c>auth_time</c>, the time of the last sign-in with a password; without them the token is issued now and carries no sign-in time.</para>
        /// </summary>
        private static string CreateToken(SecurityKeyManager securityKeyManager, string email, DateTime? expiresOverride = null, DateTimeOffset? issuedAt = null, DateTimeOffset? authenticatedAt = null)
        {
            DiGi.WebAPI.Classes.SecurityKey? securityKey = securityKeyManager.GetActive();
            if (securityKey is null)
            {
                throw new InvalidOperationException("No active security key to sign with.");
            }

            DateTime expires = expiresOverride ?? DateTime.UtcNow.AddMinutes(30);
            DateTime notBefore = (expires < DateTime.UtcNow ? expires : DateTime.UtcNow).AddSeconds(-5);   // strictly before expiry, and not in the future for a live token

            List<Claim> claims = [new Claim(ClaimTypes.Email, email), new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))];
            if (authenticatedAt is DateTimeOffset dateTimeOffset)
            {
                claims.Add(new Claim("auth_time", dateTimeOffset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));
            }

            JwtSecurityTokenHandler tokenHandler = new();
            SecurityTokenDescriptor tokenDescriptor = new()
            {
                Subject = new ClaimsIdentity(claims),
                IssuedAt = issuedAt?.UtcDateTime,
                NotBefore = notBefore,
                Expires = expires,
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(securityKey.GetBytes()), SecurityAlgorithms.HmacSha256Signature)
            };

            return tokenHandler.WriteToken(tokenHandler.CreateToken(tokenDescriptor));
        }

        private static string JtiOf(string token)
        {
            JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
            return jwt.Claims.First(claim => claim.Type == JwtRegisteredClaimNames.Jti).Value;
        }

        [Fact]
        public async Task SessionUserEmailAsync_ValidToken_ReturnsEmail()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            string token = CreateToken(securityKeyManager, "reviewer@example.com");

            string? email = await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer " + token);

            Assert.Equal("reviewer@example.com", email);
        }

        [Fact]
        public async Task SessionUserEmailAsync_ValidTokenEmptyEmail_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            string token = CreateToken(securityKeyManager, "");

            string? email = await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer " + token);

            Assert.Null(email);
        }

        [Fact]
        public async Task SessionUserEmailAsync_BearerPrefixCaseInsensitive()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            string token = CreateToken(securityKeyManager, "reviewer@example.com");

            string? email = await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "bearer  " + token);

            Assert.Equal("reviewer@example.com", email);
        }

        [Fact]
        public async Task SessionUserEmailAsync_NoManager_ReturnsNull()
        {
            TokenRevocationStore tokenRevocationStore = new();

            Assert.Null(await Query.SessionUserEmailAsync(null, tokenRevocationStore, CreateSessionValidityStore(), "Bearer whatever"));
        }

        [Fact]
        public async Task SessionUserEmailAsync_NoStore_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, null, CreateSessionValidityStore(), "Bearer whatever"));
        }

        [Fact]
        public async Task SessionUserEmailAsync_MalformedHeader_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "NotBearer xyz"));
            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer"));
            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), null));
            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), ""));
        }

        [Fact]
        public async Task SessionUserEmailAsync_WrongSignature_ReturnsNull()
        {
            SecurityKeyManager signingManager = new();
            _ = signingManager.Generate();

            SecurityKeyManager validatingManager = new();
            _ = validatingManager.Generate();

            TokenRevocationStore tokenRevocationStore = new();

            string token = CreateToken(signingManager, "reviewer@example.com");

            Assert.Null(await Query.SessionUserEmailAsync(validatingManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer " + token));
        }

        [Fact]
        public async Task SessionUserEmailAsync_RevokedToken_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            string token = CreateToken(securityKeyManager, "reviewer@example.com");

            Assert.Equal("reviewer@example.com", await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer " + token));

            tokenRevocationStore.Revoke(JtiOf(token), DateTimeOffset.UtcNow.AddHours(1));

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer " + token));
        }

        /// <summary>
        /// A revoked token that has just expired stays refused: the lifetime check accepts it within its clock skew, so the revocation has to outlive the expiry.
        /// </summary>
        [Fact]
        public async Task SessionUserEmailAsync_RevokedTokenWithinClockSkew_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            DateTime expires = DateTime.UtcNow.AddMinutes(-1);
            string token = CreateToken(securityKeyManager, "reviewer@example.com", expires);

            Assert.Equal("reviewer@example.com", await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer " + token));

            tokenRevocationStore.Revoke(JtiOf(token), new DateTimeOffset(expires, TimeSpan.Zero));

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer " + token));
        }

        [Fact]
        public async Task SessionUserEmailAsync_ExpiredToken_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            // Well past the default 5-minute validation clock skew, so the refusal is not a boundary artefact.
            string token = CreateToken(securityKeyManager, "reviewer@example.com", DateTime.UtcNow.AddMinutes(-10));

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), "Bearer " + token));
        }
    }
}