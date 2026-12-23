using System;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the small helpers of the pairing and session routes: the typed user code is looked up without its hyphen and case, the shown one has two groups of four, the stored hashes are SHA-256 hexadecimal of the text as it travels, the country of a request only accepts what Cloudflare attaches, outside text with control characters is told from clean text, and a key older than 30 days calls for its rotation.
        /// </summary>
        [Fact]
        public async Task NodeHelpers()
        {
            // A typed code is normalized to the characters of the alphabet, uppercased.
            Assert.Equal("K7Q4MZ23", Query.UserCodeKey("K7Q-4MZ-23"));
            Assert.Equal("K7Q4MZ23", Query.UserCodeKey("k7q 4mz 23"));
            Assert.Equal("K7Q4MZ23", Query.UserCodeKey("K7Q4MZ23"));
            Assert.Null(Query.UserCodeKey(null));
            Assert.Null(Query.UserCodeKey("   "));
            Assert.Null(Query.UserCodeKey("---"));

            // The shown code has two groups of four.
            Assert.Equal("K7Q4-MZ23", Query.UserCodeText("K7Q4MZ23"));
            Assert.Null(Query.UserCodeText("K7Q4MZ2"));
            Assert.Null(Query.UserCodeText(null));

            // The stored identity of a secret is the SHA-256 of its text, lowercase hexadecimal, and it is not the secret.
            Assert.Equal("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", Query.SessionTokenHash("test"));
            Assert.Equal(Query.SessionTokenHash("digi_node_abc"), Query.SessionTokenHash("digi_node_abc"));
            Assert.NotEqual(Query.SessionTokenHash("digi_node_abc"), Query.SessionTokenHash("digi_node_abd"));
            Assert.Null(Query.SessionTokenHash(null));
            Assert.Equal(Query.SessionTokenHash("abc"), Query.DeviceCodeHash("abc"));
            Assert.Null(Query.DeviceCodeHash(" "));
            Assert.Equal("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", DiGi.Node.Query.KeyPublicHash("test"));
            Assert.Null(DiGi.Node.Query.KeyPublicHash(null));

            // Only a two-letter country code is taken; anything else is ignored.
            Microsoft.AspNetCore.Http.DefaultHttpContext defaultHttpContext = new();
            Assert.Null(Query.IpCountry(defaultHttpContext.Request));
            defaultHttpContext.Request.Headers[DiGi.Node.Constants.HeaderName.IpCountry] = "PL";
            Assert.Equal("PL", Query.IpCountry(defaultHttpContext.Request));
            defaultHttpContext.Request.Headers[DiGi.Node.Constants.HeaderName.IpCountry] = "pl";
            Assert.Equal("PL", Query.IpCountry(defaultHttpContext.Request));
            defaultHttpContext.Request.Headers[DiGi.Node.Constants.HeaderName.IpCountry] = "POLAND";
            Assert.Null(Query.IpCountry(defaultHttpContext.Request));
            defaultHttpContext.Request.Headers[DiGi.Node.Constants.HeaderName.IpCountry] = "P1";
            Assert.Null(Query.IpCountry(defaultHttpContext.Request));

            // Control characters in text that came from outside are told from clean text.
            Assert.False(Query.HasControlCharacters(null));
            Assert.False(Query.HasControlCharacters("Laptop"));
            Assert.True(Query.HasControlCharacters("Lap\ntop"));
            Assert.True(Query.HasControlCharacters("Lap\u0000top"));

            // A key older than 30 days opens only the rotation routes; a missing key age never calls for one.
            DateTimeOffset now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
            Assert.False(Query.IsNodeKeyRotationDue(null, now));
            Assert.False(Query.IsNodeKeyRotationDue(new DiGi.Node.Classes.Node((DiGi.Node.Classes.Node?)null), now));
            Assert.False(Query.IsNodeKeyRotationDue(Node(now.AddMinutes(-1)), now));
            Assert.False(Query.IsNodeKeyRotationDue(Node(now - DiGi.Node.Constants.Duration.KeyRotation), now));
            Assert.True(Query.IsNodeKeyRotationDue(Node(now - DiGi.Node.Constants.Duration.KeyRotation - TimeSpan.FromSeconds(1)), now));

            // The user session check denies without a manager or a revocation store - a host without the user
            // extension has neither - and a machine's token is never a user session.
            Assert.Null((await Query.SessionUserEmailAsync(null, null, null, "Bearer abc")).Email);
            DiGi.WebAPI.Classes.SecurityKeyManager securityKeyManager = new();
            securityKeyManager.Add(new DiGi.WebAPI.Classes.SecurityKey());
            DiGi.WebAPI.Classes.TokenRevocationStore tokenRevocationStore = new();
            DiGi.WebAPI.Classes.SessionValidityStore sessionValidityStore = new(new TestSessionsValidFromProvider());
            Assert.Null((await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, null)).Email);
            Assert.Null((await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer not-a-jwt")).Email);
            Assert.Null((await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer digi_node_abc")).Email);
            Assert.Null((await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "digi_node_abc")).Email);

            // A session its own manager signed resolves to its account.
            string token = TokenString(securityKeyManager, "xunit.node@example.com")!;
            Assert.Equal("xunit.node@example.com", (await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token)).Email);

            // A token a key of another manager signed is refused: the signature is checked against the keys of
            // this manager.
            DiGi.WebAPI.Classes.SecurityKeyManager securityKeyManager_Other = new();
            securityKeyManager_Other.Add(new DiGi.WebAPI.Classes.SecurityKey());
            Assert.Null((await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + TokenString(securityKeyManager_Other, "xunit.node@example.com"))).Email);

            // A revoked session is refused from then on.
            string token_Revoked = TokenString(securityKeyManager, "xunit.node@example.com")!;
            tokenRevocationStore.Revoke(Jti(token_Revoked), DateTimeOffset.UtcNow.AddHours(1));
            Assert.Null((await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Revoked)).Email);

            static DiGi.Node.Classes.Node Node(DateTimeOffset keyCreatedAt)
            {
                return new DiGi.Node.Classes.Node(
                    Guid.NewGuid(),
                    1,
                    "xunit@example.com",
                    DiGi.Node.Enums.NodeKeyKind.Software,
                    keyCreatedAt,
                    "Laptop",
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    DiGi.Node.Enums.NodeState.Undefined,
                    DiGi.Node.Enums.NodeBusyReason.Undefined,
                    false,
                    true,
                    null,
                    null,
                    DateTimeOffset.UtcNow,
                    null);
            }
        }

        /// <summary>
        /// Mints a user session JWT the way the user extension's <c>Create.TokenString</c> does, without referencing that extension: the account's e-mail, a jti of its own, and the time of the password in <c>auth_time</c> when there is one.
        /// </summary>
        /// <param name="securityKeyManager">The manager whose key signs the token.</param>
        /// <param name="email">The account of the session.</param>
        /// <param name="authenticatedAt">When the user entered their password, or null for a session that is never fresh.</param>
        /// <returns>The signed token, or null when the manager holds no key.</returns>
        private static string? TokenString(DiGi.WebAPI.Classes.SecurityKeyManager securityKeyManager, string? email, DateTimeOffset? authenticatedAt = null)
        {
            DiGi.WebAPI.Classes.SecurityKey? securityKey = securityKeyManager.SecurityKeys.FirstOrDefault();
            if (securityKey is null || string.IsNullOrWhiteSpace(email))
            {
                return null;
            }

            System.Collections.Generic.List<System.Security.Claims.Claim> claims =
            [
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, email),
                new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            ];
            if (authenticatedAt is DateTimeOffset dateTimeOffset)
            {
                claims.Add(new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.AuthTime, dateTimeOffset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), System.Security.Claims.ClaimValueTypes.Integer64));
            }

            System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler tokenHandler = new();
            Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor tokenDescriptor = new()
            {
                Subject = new System.Security.Claims.ClaimsIdentity(claims),
                Expires = DateTime.UtcNow.AddHours(1),
                SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(securityKey.GetBytes()), Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256Signature),
            };

            return tokenHandler.WriteToken(tokenHandler.CreateToken(tokenDescriptor));
        }

        /// <summary>
        /// Reads the jti of a minted token, the identifier its revocation is recorded under.
        /// </summary>
        /// <param name="token">The token.</param>
        /// <returns>The jti claim.</returns>
        private static string Jti(string token)
        {
            return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token).Claims.First(x => x.Type == System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti).Value;
        }
    }
}
