using DiGi.GIS.WebAPI.Classes;
using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies DiGi-Organization/DiGi.GIS.WebAPI#113: a token issued before <c>users.sessions_valid_from</c> answers null, and one issued after it, or at exactly that time, is accepted.
        /// <para>The same older token is still refused by a new store over the same value, which is what a restarted host has.</para>
        /// </summary>
        [Fact]
        public async Task SessionUserEmailAsync_IssuedBeforeSessionsValidFrom_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            // Whole seconds, as a token carries them.
            DateTimeOffset validFrom = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 600);
            SessionsValidFromProvider_Test sessionsValidFromProvider = new() { ValidFrom = validFrom };
            SessionValidityStore sessionValidityStore = CreateSessionValidityStore(sessionsValidFromProvider);

            string token_Before = CreateToken(securityKeyManager, "reviewer@example.com", issuedAt: validFrom.AddSeconds(-1));
            string token_Same = CreateToken(securityKeyManager, "reviewer@example.com", issuedAt: validFrom);
            string token_After = CreateToken(securityKeyManager, "reviewer@example.com", issuedAt: validFrom.AddSeconds(1));

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Before));
            Assert.Equal("reviewer@example.com", await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Same));
            Assert.Equal("reviewer@example.com", await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_After));

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(sessionsValidFromProvider), "Bearer " + token_Before));
        }

        /// <summary>
        /// Verifies that a session is judged by its sign-in time (<c>auth_time</c>) when it carries one: a refresh gives a session signed in before the password change a later issue time, and it stays refused.
        /// </summary>
        [Fact]
        public async Task SessionUserEmailAsync_RefreshedOldSession_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            DateTimeOffset validFrom = DateTimeOffset.UtcNow.AddMinutes(-10);
            SessionValidityStore sessionValidityStore = CreateSessionValidityStore(new SessionsValidFromProvider_Test() { ValidFrom = validFrom });

            string token_Refreshed = CreateToken(securityKeyManager, "reviewer@example.com", issuedAt: validFrom.AddMinutes(5), authenticatedAt: validFrom.AddMinutes(-5));
            string token_SignedInAfter = CreateToken(securityKeyManager, "reviewer@example.com", issuedAt: validFrom.AddMinutes(5), authenticatedAt: validFrom.AddMinutes(5));

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_Refreshed));
            Assert.Equal("reviewer@example.com", await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, "Bearer " + token_SignedInAfter));
        }

        /// <summary>
        /// Verifies that a value changed in the database - as the tray changes it, without the host knowing - is seen within 60 s: the remembered value answers until then, and the session is refused after it.
        /// </summary>
        [Fact]
        public async Task SessionUserEmailAsync_ValueChangedInDatabase_SeenWithinAMinute()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            SessionsValidFromProvider_Test sessionsValidFromProvider = new();
            TimeProvider_Test timeProvider = new();
            SessionValidityStore sessionValidityStore = CreateSessionValidityStore(sessionsValidFromProvider, timeProvider);

            string authorizationHeader = "Bearer " + CreateToken(securityKeyManager, "reviewer@example.com", issuedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
            Assert.Equal("reviewer@example.com", await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, authorizationHeader));

            sessionsValidFromProvider.ValidFrom = DateTimeOffset.UtcNow;
            timeProvider.Advance(TimeSpan.FromSeconds(59));
            Assert.Equal("reviewer@example.com", await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, authorizationHeader));

            timeProvider.Advance(TimeSpan.FromSeconds(2));
            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, authorizationHeader));
        }

        /// <summary>
        /// Verifies that a host without the user singletons still answers null, the session store among them: a token is never accepted unjudged.
        /// </summary>
        [Fact]
        public async Task SessionUserEmailAsync_NoSessionValidityStore_ReturnsNull()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();

            string authorizationHeader = "Bearer " + CreateToken(securityKeyManager, "reviewer@example.com");

            Assert.Null(await Query.SessionUserEmailAsync(securityKeyManager, tokenRevocationStore, null, authorizationHeader));
            Assert.Null(await Query.SessionUserEmailAsync(null, null, null, authorizationHeader));
        }

        /// <summary>
        /// Verifies that <see cref="Query.UserEmailAsync"/> refuses a session token older than the password change and still accepts a personal access token, which is not a session.
        /// </summary>
        [Fact]
        public async Task UserEmailAsync_EndedSession_ReturnsNull_AccessTokenStillAccepted()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();
            SessionValidityStore sessionValidityStore = CreateSessionValidityStore(new SessionsValidFromProvider_Test() { ValidFrom = DateTimeOffset.UtcNow });
            AccessTokenValidator_Fixed accessTokenValidator = new();

            string authorizationHeader = "Bearer " + CreateToken(securityKeyManager, "reviewer@example.com", issuedAt: DateTimeOffset.UtcNow.AddMinutes(-5));

            Assert.Null(await Query.UserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, accessTokenValidator, authorizationHeader, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead));
            Assert.Equal("reviewer@example.com", await Query.UserEmailAsync(securityKeyManager, tokenRevocationStore, sessionValidityStore, accessTokenValidator, "Bearer digi_pat_known", DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead));
        }

        /// <summary>
        /// Verifies that a GIS route answers the same 401 to an ended session as to any token it rejects, and lets a session issued after the change through to its read.
        /// </summary>
        [Fact]
        public async Task GetRandomBuilding2DReferenceAsync_EndedSession_Answers401()
        {
            using GISWebAPIConfigurationFileWatcher watcher = new(ConfigurationFilePath());
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            DateTimeOffset validFrom = DateTimeOffset.UtcNow.AddMinutes(-10);

            async Task<IActionResult> ActionResultAsync(DateTimeOffset issuedAt)
            {
                DefaultHttpContext httpContext = new();
                httpContext.Request.Headers.Authorization = "Bearer " + CreateToken(securityKeyManager, "reviewer@example.com", issuedAt: issuedAt);

                OrtoDatasController controller = new(watcher, new PostgreSQL.Classes.OrtoDatasPostgreSQLConverter(null), new PostgreSQL.Classes.Building2DPostgreSQLConverter(null), new PostgreSQL.Classes.AdministrativeAreal2DPostgreSQLConverter(null), securityKeyManager, new TokenRevocationStore(), sessionValidityStore: CreateSessionValidityStore(new SessionsValidFromProvider_Test() { ValidFrom = validFrom }));
                controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

                return await controller.GetRandomBuilding2DReferenceAsync();
            }

            Assert.IsType<UnauthorizedResult>(await ActionResultAsync(validFrom.AddMinutes(-1)));

            // Past the gate the draw has no year built store here, which is its own 503.
            Assert.Equal(503, Assert.IsType<ObjectResult>(await ActionResultAsync(validFrom.AddMinutes(1))).StatusCode);
        }

        /// <summary>
        /// Verifies over the real MVC pipeline that a session which cannot be judged, because <c>users.sessions_valid_from</c> could not be read, answers 503 with <c>Retry-After</c> and not 401, which would sign the user out - and that the controllers take the store from the services.
        /// </summary>
        [MediumFact]
        public async Task SessionValidityUnavailable_Answers503()
        {
            string path = ConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                SecurityKeyManager securityKeyManager = new();
                _ = securityKeyManager.Generate();
                SessionsValidFromProvider_Test sessionsValidFromProvider = new() { IsUnavailable = true };

                WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
                webApplicationBuilder.WebHost.UseTestServer();
                webApplicationBuilder.Services.AddSingleton(gISWebAPIConfigurationFileWatcher);
                webApplicationBuilder.Services.AddSingleton(new PostgreSQL.Classes.OrtoDatasPostgreSQLConverter(null));
                webApplicationBuilder.Services.AddSingleton(new PostgreSQL.Classes.Building2DPostgreSQLConverter(null));
                webApplicationBuilder.Services.AddSingleton(new PostgreSQL.Classes.AdministrativeAreal2DPostgreSQLConverter(null));
                webApplicationBuilder.Services.AddSingleton(securityKeyManager);
                webApplicationBuilder.Services.AddSingleton(new TokenRevocationStore());
                webApplicationBuilder.Services.AddSingleton(CreateSessionValidityStore(sessionsValidFromProvider));
                webApplicationBuilder.Services.AddControllers().AddApplicationPart(typeof(OrtoDatasController).Assembly);

                await using WebApplication webApplication = webApplicationBuilder.Build();
                webApplication.MapControllers();
                await webApplication.StartAsync();

                using HttpClient httpClient = webApplication.GetTestClient();
                httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken(securityKeyManager, "reviewer@example.com"));

                await AssertTransient503Async(await httpClient.GetAsync("gis/ortodatas/randombuilding2dreference"));

                // The same request once the value can be read: nothing was remembered of the failed read.
                sessionsValidFromProvider.IsUnavailable = false;
                sessionsValidFromProvider.ValidFrom = DateTimeOffset.UtcNow.AddMinutes(1);
                using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync("gis/ortodatas/randombuilding2dreference");
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }
    }
}
