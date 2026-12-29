using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.xUnit
{
    /// <summary>
    /// Wraps an in-memory server hosting the UserController pipeline, wired through the same Modify.InitializeAsync that the deployed extension host invokes.
    /// </summary>
    internal sealed class UserWebAPIHost : IAsyncDisposable
    {
        private readonly WebApplication webApplication;

        private UserWebAPIHost(WebApplication webApplication, HttpClient httpClient)
        {
            this.webApplication = webApplication;
            HttpClient = httpClient;
        }

        /// <summary>
        /// Gets the HTTP client wired to the in-memory server.
        /// </summary>
        public HttpClient HttpClient { get; }

        /// <summary>
        /// Gets the security key manager singleton whose keys sign and validate the tokens of the in-memory server.
        /// </summary>
        public SecurityKeyManager SecurityKeyManager
        {
            get
            {
                return webApplication.Services.GetRequiredService<SecurityKeyManager>();
            }
        }

        /// <summary>
        /// Gets the personal access token validator singleton the user extension registers for other extensions' routes.
        /// </summary>
        public DiGi.WebAPI.Interfaces.IAccessTokenValidator AccessTokenValidator
        {
            get
            {
                return webApplication.Services.GetRequiredService<DiGi.WebAPI.Interfaces.IAccessTokenValidator>();
            }
        }

        /// <summary>
        /// Builds and starts the in-memory server, wiring authentication, revocation checking and the UserController through Modify.InitializeAsync.
        /// </summary>
        /// <param name="sessionsValidFromProvider">Replaces the database read of <c>sessions_valid_from</c>, for the facts that need no database; null keeps the one the extension registers.</param>
        /// <returns>A started <see cref="UserWebAPIHost"/>.</returns>
        public static async Task<UserWebAPIHost> CreateAsync(DiGi.WebAPI.Interfaces.ISessionsValidFromProvider? sessionsValidFromProvider = null)
        {
            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();

            // Registered first, so it wins over the extension's own.
            if (sessionsValidFromProvider is not null)
            {
                _ = webApplicationBuilder.Services.AddSingleton(sessionsValidFromProvider);
            }

            await webApplicationBuilder.Services.InitializeAsync();

            IMvcBuilder mvcBuilder = webApplicationBuilder.Services.AddControllers();
            _ = mvcBuilder.AddApplicationPart(typeof(Classes.UserController).Assembly);

            WebApplication webApplication = webApplicationBuilder.Build();
            _ = webApplication.UseAuthentication();
            _ = webApplication.UseAuthorization();
            _ = webApplication.MapControllers();
            await webApplication.StartAsync();

            HttpClient httpClient = webApplication.GetTestClient();
            return new UserWebAPIHost(webApplication, httpClient);
        }

        /// <summary>
        /// Shuts down and disposes the in-memory server and its client.
        /// </summary>
        /// <returns>A <see cref="ValueTask"/> representing the asynchronous operation.</returns>
        public async ValueTask DisposeAsync()
        {
            HttpClient.Dispose();
            await webApplication.DisposeAsync();
        }
    }
}
