using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.WebAPI.Classes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves what a password change does to the user session check of DiGi.Node.WebAPI (DiGi-Organization/DiGi.Node#36): a session signed in before <c>users.sessions_valid_from</c> is refused, refreshed or not, also by a store that starts empty, as after a restart; one of the same second or later is accepted; an account without the value keeps its session; a host without the store, a token without its issue time and a value that cannot be read let nothing through; and a personal access token is not a session.
        /// </summary>
        [Fact]
        public async Task UserPrincipalAsync_EndedSession()
        {
            SecurityKeyManager securityKeyManager = new();
            securityKeyManager.Add(new SecurityKey());
            TokenRevocationStore tokenRevocationStore = new();
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();
            SessionValidityStore sessionValidityStore = new(testSessionsValidFromProvider);

            const string email = "xunit.node.ended@example.com";

            // The value of the database carries a fraction of a second, a token does not.
            DateTimeOffset validFrom = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds());
            testSessionsValidFromProvider.Set(email, validFrom.AddMilliseconds(900));

            string token_Before = Session(securityKeyManager, email, validFrom.AddSeconds(-1), validFrom.AddSeconds(-1));
            string token_Same = Session(securityKeyManager, email, validFrom, validFrom);
            string token_After = Session(securityKeyManager, email, validFrom.AddSeconds(1), validFrom.AddSeconds(1));

            Assert.Equal((null, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Before));
            Assert.Equal((email, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Same));
            Assert.Equal((email, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_After));

            // The sign-in counts, not the issue: a session refreshed after the change stays ended. A token without
            // auth_time is judged by its issue time.
            string token_Refreshed = Session(securityKeyManager, email, validFrom.AddMinutes(5), validFrom.AddSeconds(-1));
            string token_IssuedBefore = Session(securityKeyManager, email, validFrom.AddSeconds(-1), null);
            string token_IssuedAfter = Session(securityKeyManager, email, validFrom.AddSeconds(1), null);
            Assert.Equal((null, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Refreshed));
            Assert.Equal((null, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_IssuedBefore));
            Assert.Equal((email, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_IssuedAfter));

            // A restart forgets nothing: the value is in the database, not in the memory of the store.
            SessionValidityStore sessionValidityStore_Restarted = new(testSessionsValidFromProvider);
            Assert.Equal(1, sessionValidityStore.Count);
            Assert.Equal(0, sessionValidityStore_Restarted.Count);
            Assert.Equal((null, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore_Restarted, "Bearer " + token_Before));

            // An account that never changed its password keeps its session, however old the token is.
            const string email_Unchanged = "xunit.node.unchanged@example.com";
            string token_Unchanged = Session(securityKeyManager, email_Unchanged, validFrom.AddMinutes(-30), validFrom.AddMinutes(-30));
            Assert.Equal((email_Unchanged, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Unchanged));

            // A host without the store is a host without the user extension.
            (ClaimsPrincipal? claimsPrincipal, bool isUnavailable) = await Query.UserPrincipalAsync(securityKeyManager, tokenRevocationStore, null, "Bearer " + token_After);
            Assert.Null(claimsPrincipal);
            Assert.False(isUnavailable);

            // A token that does not say when it was issued cannot be judged, so it is denied.
            string token_Undated = Session(securityKeyManager, email_Unchanged, null, null);
            Assert.Equal((null, false), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Undated));

            // A personal access token is not a session: neither the value of the account nor a failed read ends it.
            TestAccessTokenValidator testAccessTokenValidator = new();
            string accessToken = testAccessTokenValidator.Issue(email, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);
            testSessionsValidFromProvider.ReadsBeforeFailure = 0;
            SessionValidityStore sessionValidityStore_Unreadable = new(testSessionsValidFromProvider);
            Assert.Equal((email, false, false), await Query.UserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore_Unreadable, testAccessTokenValidator, "Bearer " + accessToken, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead));

            // A value that cannot be read denies the session and says so apart from an ended one.
            Assert.Equal((null, true), await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore_Unreadable, "Bearer " + token_After));
            Assert.Equal((null, false, true), await Query.UserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore_Unreadable, testAccessTokenValidator, "Bearer " + token_After, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead));
        }

        /// <summary>
        /// Proves on every <c>node/user/</c> route that a session signed in before <c>users.sessions_valid_from</c> answers 401, pairing approval and the routes that need a fresh session included, while a session of that time and a <c>node.read</c> token of the same account are still taken.
        /// <para>Needs no database: a refusal comes before any read of it, and an accepted caller is told by any other answer.</para>
        /// </summary>
        [MediumFact]
        public async Task NodeUserRoutes_EndedSessionIsRefused()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            DateTimeOffset validFrom = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds());
            nodeWebAPIHost.SessionsValidFromProvider.Set(nodeUser.Email!, validFrom);

            // Signed in a second before the change, and still fresh enough for every route that asks for it.
            string token_Ended = Session(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email!, validFrom.AddSeconds(-1), validFrom.AddSeconds(-1));
            string token_Kept = Session(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email!, validFrom, validFrom);
            string accessToken = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);

            List<(string Method, string Route)> routes = UserRoutes(nodeWebAPIHost);
            Assert.True(routes.Count >= 14, $"Only {routes.Count} user routes were found.");
            Assert.Contains(("POST", "node/user/pairings/approve"), routes);
            Assert.Contains(("GET", "node/user/nodes"), routes);

            List<string> mismatches = [];
            foreach ((string method, string route) in routes)
            {
                string path = Regex.Replace(route, @"\{[^}]+\}", Guid.NewGuid().ToString());
                DiGi.Core.Interfaces.ISerializableObject? serializableObject = UserRouteBody(method, route);

                using HttpResponseMessage httpResponseMessage_Ended = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), path, token_Ended, serializableObject);
                if (httpResponseMessage_Ended.StatusCode != HttpStatusCode.Unauthorized)
                {
                    mismatches.Add($"{method} {route}, ended: {(int)httpResponseMessage_Ended.StatusCode}");
                }

                using HttpResponseMessage httpResponseMessage_Kept = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), path, token_Kept, serializableObject);
                if (httpResponseMessage_Kept.StatusCode == HttpStatusCode.Unauthorized)
                {
                    mismatches.Add($"{method} {route}, kept: {(int)httpResponseMessage_Kept.StatusCode}");
                }
            }

            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));

            foreach (string route in new string[] { "node/user/nodes", "node/user/packages", "node/user/jobs", "node/user/events" })
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, route, accessToken);
                Assert.NotEqual(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
            }
        }

        /// <summary>
        /// Proves on every <c>node/user/</c> route that a <c>sessions_valid_from</c> that cannot be read answers 503 <c>DatabaseUnavailable</c> with <c>Retry-After</c>, never the 401 the web pages take for a spent session, also when it fails only at the second look of a route that asks for a fresh session.
        /// <para>Needs no database: the refusal comes before any read of it.</para>
        /// </summary>
        [MediumFact]
        public async Task NodeUserRoutes_UnreadableSessionAnswers503()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);

            List<(string Method, string Route)> routes = UserRoutes(nodeWebAPIHost);
            Assert.True(routes.Count >= 14, $"Only {routes.Count} user routes were found.");

            nodeWebAPIHost.SessionsValidFromProvider.ReadsBeforeFailure = 0;

            List<string> mismatches = [];
            foreach ((string method, string route) in routes)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), Regex.Replace(route, @"\{[^}]+\}", Guid.NewGuid().ToString()), token, UserRouteBody(method, route));
                if (!await IsDatabaseUnavailableAsync(httpResponseMessage))
                {
                    mismatches.Add($"{method} {route}: {(int)httpResponseMessage.StatusCode}");
                }
            }

            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));

            // The store is made to read again each time, so the first look of a route succeeds and the second fails.
            SessionValidityStore sessionValidityStore = (SessionValidityStore)nodeWebAPIHost.Services.GetService(typeof(SessionValidityStore))!;

            foreach ((HttpMethod httpMethod, string route) in new (HttpMethod, string)[] { (HttpMethod.Post, "node/user/pairings/approve"), (HttpMethod.Delete, $"node/user/nodes?id={Guid.NewGuid()}"), (HttpMethod.Post, "node/user/settings") })
            {
                int count = 0;
                nodeWebAPIHost.SessionsValidFromProvider.Reading = x =>
                {
                    count++;
                    sessionValidityStore.Forget(x);
                };
                nodeWebAPIHost.SessionsValidFromProvider.ResetReads(1);

                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, httpMethod, route, token);
                Assert.True(await IsDatabaseUnavailableAsync(httpResponseMessage), $"{httpMethod} {route}: {(int)httpResponseMessage.StatusCode}");
                Assert.Equal(2, count);
            }

            static async Task<bool> IsDatabaseUnavailableAsync(HttpResponseMessage httpResponseMessage)
            {
                string text = await httpResponseMessage.Content.ReadAsStringAsync();
                return httpResponseMessage.StatusCode == HttpStatusCode.ServiceUnavailable && text.Contains(DiGi.Node.Constants.NodeErrorCode.DatabaseUnavailable, StringComparison.Ordinal) && httpResponseMessage.Headers.RetryAfter is not null;
            }
        }

        /// <summary>
        /// The body of a request of a user route: the routes that read theirs before anything else get one that is valid, every other one the empty default.
        /// </summary>
        /// <param name="method">The method of the route.</param>
        /// <param name="route">The route.</param>
        /// <returns>The body, or null for the default.</returns>
        private static DiGi.Core.Interfaces.ISerializableObject? UserRouteBody(string method, string route)
        {
            return $"{method} {route}" switch
            {
                "POST node/user/jobs" => new NodeJobCreateRequest(Guid.NewGuid(), NodeJobTarget.Node, Guid.NewGuid(), "{}", Guid.NewGuid()),
                "POST node/user/workflows" => new NodeWorkflowCreateRequest("study", "1.0.0", "{}", NodeJobTarget.OwnNodes, null, Guid.NewGuid()),
                "POST node/user/events/read" => new NodeEventReadRequest([Guid.NewGuid()], null),
                _ => null,
            };
        }

        /// <summary>
        /// Mints a session with the given times. After a sign-in with a password <c>iat</c> and <c>auth_time</c> say the same; a refreshed session has a later <c>iat</c>.
        /// </summary>
        /// <param name="securityKeyManager">The manager whose key signs the token.</param>
        /// <param name="email">The account of the session.</param>
        /// <param name="issuedAt">The <c>iat</c> of the token, or null for none.</param>
        /// <param name="authenticatedAt">The <c>auth_time</c> of the token, or null for none.</param>
        /// <returns>The signed token.</returns>
        private static string Session(SecurityKeyManager securityKeyManager, string email, DateTimeOffset? issuedAt, DateTimeOffset? authenticatedAt)
        {
            System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler tokenHandler = new() { SetDefaultTimesOnTokenCreation = false };

            List<Claim> claims =
            [
                new Claim(ClaimTypes.Email, email),
                new Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            ];
            if (authenticatedAt is DateTimeOffset dateTimeOffset)
            {
                claims.Add(new Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.AuthTime, dateTimeOffset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));
            }

            Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor tokenDescriptor = new()
            {
                Subject = new ClaimsIdentity(claims),
                IssuedAt = issuedAt?.UtcDateTime,
                Expires = DateTime.UtcNow.AddHours(1),
                SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(securityKeyManager.SecurityKeys.First().GetBytes()), Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256Signature),
            };

            return tokenHandler.WriteToken(tokenHandler.CreateToken(tokenDescriptor));
        }
    }
}
