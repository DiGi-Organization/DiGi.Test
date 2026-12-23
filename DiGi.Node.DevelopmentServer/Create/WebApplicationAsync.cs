using DiGi.Node.Classes;
using DiGi.Node.DevelopmentServer.Classes;
using DiGi.Node.Interfaces;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.WebAPI;
using DiGi.Node.WebAPI.Classes;
using DiGi.PostgreSQL.Classes;
using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;

namespace DiGi.Node.DevelopmentServer
{
    public static partial class Create
    {
        /// <summary>
        /// Creates the server: the node service as the deployed host starts it, with its timers, but with one account of its own, the keys of the state and a development database. It is not started yet.
        /// </summary>
        /// <param name="developmentServerState">The keys and the port.</param>
        /// <param name="connectionData">The database; see <see cref="Query.IsDevelopmentDatabase(ConnectionData?)"/>.</param>
        /// <param name="directory">The folder the artifacts and workflows are kept in.</param>
        /// <param name="address">The private address to listen on besides this computer, or null for none.</param>
        /// <returns>The server.</returns>
        public static async Task<WebApplication> WebApplicationAsync(DevelopmentServerState developmentServerState, ConnectionData connectionData, string directory, string? address)
        {
            if (!Query.IsDevelopmentDatabase(connectionData))
            {
                throw new ArgumentException("The database has to be on this computer, and its name has to end with _development.", nameof(connectionData));
            }

            if (address is not null && !Query.IsPrivateAddress(address))
            {
                throw new ArgumentException("The address has to be a private IPv4 address: 10.x, 172.16-31.x or 192.168.x.", nameof(address));
            }

            // The service reads its settings beside its own assembly. The committed file switches it off.
            string directory_Extension = Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!;
            string json = JsonSerializer.Serialize(new { Enabled = true, ArtifactsDirectory = Path.Combine(directory, "artifacts"), WorkflowsDirectory = Path.Combine(directory, "workflows") });
            await File.WriteAllTextAsync(Path.Combine(directory_Extension, "Node.json"), json);

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder(new WebApplicationOptions() { ContentRootPath = directory_Extension });
            webApplicationBuilder.Logging.SetMinimumLevel(LogLevel.Warning);
            webApplicationBuilder.WebHost.ConfigureKestrel(x =>
            {
                x.ListenLocalhost(developmentServerState.Port);
                if (address is not null)
                {
                    x.Listen(IPAddress.Parse(address), developmentServerState.Port);
                }
            });

            NodePostgreSQLConverter nodePostgreSQLConverter = new(connectionData);
            if (!await nodePostgreSQLConverter.CreateTablesAsync())
            {
                throw new InvalidOperationException("The tables could not be created.");
            }

            SecurityKeyManager securityKeyManager = new();
            securityKeyManager.Add(new SecurityKey(developmentServerState.SessionKey));
            string[] texts = developmentServerState.TrialKey?.Split('|') ?? [];

            // A service that is registered before is kept.
            IServiceCollection serviceCollection = webApplicationBuilder.Services;
            serviceCollection.AddSingleton(nodePostgreSQLConverter);
            serviceCollection.AddSingleton<IUserDirectory>(new DevelopmentUserDirectory());
            serviceCollection.AddSingleton(securityKeyManager);
            serviceCollection.AddSingleton(new TokenRevocationStore());
            serviceCollection.AddSingleton(new SessionValidityStore(new DevelopmentSessionsValidFromProvider()));
            serviceCollection.AddSingleton(new NodeAdminConfiguration(true, developmentServerState.OperatorKey, texts.Length == 2 ? [new PackageKey(texts[0], texts[1])] : []));
            await serviceCollection.InitializeAsync();
            serviceCollection.AddControllers().AddApplicationPart(typeof(NodeReleaseController).Assembly);

            WebApplication result = webApplicationBuilder.Build();
            result.Use(async (httpContext, requestDelegate) =>
            {
                IPAddress? iPAddress = httpContext.Connection.RemoteIpAddress;
                bool isLocalOnly = Query.IsLocalOnly(httpContext.Request.Path);
                if (isLocalOnly && (iPAddress is null || !IPAddress.IsLoopback(iPAddress)))
                {
                    httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
                }
                else
                {
                    await requestDelegate(httpContext);
                }

                // What the machines do, to follow an interruption; the commands of this computer are left out.
                if (!isLocalOnly || httpContext.Response.StatusCode == StatusCodes.Status403Forbidden)
                {
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss.f} {iPAddress} {httpContext.Request.Method} {httpContext.Request.Path} {httpContext.Response.StatusCode}"));
                }
            });
            result.UseAuthentication();
            result.UseAuthorization();
            result.MapControllers();

            return result;
        }
    }
}
