using DiGi.Node.PostgreSQL.Classes;
using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    /// <summary>
    /// Wraps an in-memory server hosting the DiGi.Node.WebAPI controllers, wired through the same Modify.InitializeAsync that the deployed extension host invokes.
    /// <para>The database is the second test database of D12 (<c>DiGi.Test/user files/Node_WebAPI_PostgreSQL_Test.conf</c>), so the route facts do not collide with the DiGi.Node.PostgreSQL facts. Without that file the host carries a converter with no connection and every database fact skips.</para>
    /// </summary>
    internal sealed class NodeWebAPIHost : IAsyncDisposable
    {
        private readonly WebApplication webApplication;

        private NodeWebAPIHost(WebApplication webApplication, HttpClient httpClient, TestUserDirectory testUserDirectory, NodePostgreSQLConverter nodePostgreSQLConverter, SecurityKeyManager securityKeyManager, DiGi.Node.WebAPI.Classes.NodeHeartbeatSignal nodeHeartbeatSignal, TestAccessTokenValidator testAccessTokenValidator, TestSessionsValidFromProvider testSessionsValidFromProvider, bool hasDatabase)
        {
            this.webApplication = webApplication;
            HttpClient = httpClient;
            UserDirectory = testUserDirectory;
            Converter = nodePostgreSQLConverter;
            SecurityKeyManager = securityKeyManager;
            HeartbeatSignal = nodeHeartbeatSignal;
            AccessTokenValidator = testAccessTokenValidator;
            SessionsValidFromProvider = testSessionsValidFromProvider;
            HasDatabase = hasDatabase;
        }

        /// <summary>
        /// Gets the HTTP client wired to the in-memory server.
        /// </summary>
        public HttpClient HttpClient { get; }

        /// <summary>
        /// Gets the user directory the facts create their accounts in.
        /// </summary>
        public TestUserDirectory UserDirectory { get; }

        /// <summary>
        /// Gets the database converter of the host; it carries no connection when no test database is configured.
        /// </summary>
        public NodePostgreSQLConverter Converter { get; }

        /// <summary>
        /// Gets the security key manager whose keys sign and validate the user sessions of the in-memory server.
        /// </summary>
        public SecurityKeyManager SecurityKeyManager { get; }

        /// <summary>
        /// Gets the heartbeat signal of the host, the same instance the controllers wake a held heartbeat through.
        /// </summary>
        public DiGi.Node.WebAPI.Classes.NodeHeartbeatSignal HeartbeatSignal { get; }

        /// <summary>
        /// Gets the validator the facts issue their personal access tokens with.
        /// </summary>
        public TestAccessTokenValidator AccessTokenValidator { get; }

        /// <summary>
        /// Gets the source of the time from which the sessions of an account are valid, the values the session store of the host reads.
        /// </summary>
        public TestSessionsValidFromProvider SessionsValidFromProvider { get; }

        /// <summary>
        /// Gets the settings for everybody that the host keeps in memory, the same instance the controllers renew after a change.
        /// </summary>
        public DiGi.Node.WebAPI.Classes.NodeSettingCache SettingCache => webApplication.Services.GetRequiredService<DiGi.Node.WebAPI.Classes.NodeSettingCache>();

        /// <summary>
        /// Gets the settings of the running service, the same instance the routes read and raise their operator alarms through.
        /// </summary>
        public DiGi.Node.WebAPI.Classes.NodeServiceState ServiceState => webApplication.Services.GetRequiredService<DiGi.Node.WebAPI.Classes.NodeServiceState>();

        /// <summary>
        /// Gets the pairing counters of the host, the same instance the pairing routes count against.
        /// </summary>
        public DiGi.Node.WebAPI.Classes.NodePairingLimiter PairingLimiter => webApplication.Services.GetRequiredService<DiGi.Node.WebAPI.Classes.NodePairingLimiter>();

        /// <summary>
        /// Gets the times of the passes of the timer, the same instance the events routes read.
        /// </summary>
        public DiGi.Node.WebAPI.Classes.NodeSweepState SweepState => webApplication.Services.GetRequiredService<DiGi.Node.WebAPI.Classes.NodeSweepState>();

        /// <summary>
        /// Gets the services of the host.
        /// </summary>
        public IServiceProvider Services => webApplication.Services;

        /// <summary>
        /// Gets the actions MVC found in the controllers of the host, each with its route.
        /// </summary>
        public IReadOnlyList<ActionDescriptor> ActionDescriptors => webApplication.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items;

        /// <summary>
        /// Gets the answer whether a test database is configured, so a fact that needs one skips instead of failing.
        /// </summary>
        public bool HasDatabase { get; }

        /// <summary>
        /// Builds and starts the in-memory server: the services of Modify.InitializeAsync, the test database, the user directory and the controllers.
        /// </summary>
        /// <param name="nodeAdminConfiguration">The key of the operator routes the host runs with, or null for the committed one, which denies every operator request.</param>
        /// <param name="withSweepService">Keeps the hosted timer of the sweeps; without it, the default, no pass changes the test database behind a fact.</param>
        /// <param name="timeProvider">The clock of the services, for a fact that moves time, or null for the system clock.</param>
        /// <param name="clientAddressOptions">The trusted proxies of a fact about the per-address limits. Every request then arrives from the first of them, so its <c>CF-Connecting-IP</c> header names the client. Null keeps the registered options and no address.</param>
        /// <param name="action_Services">Adds the services another extension would, or null.</param>
        /// <returns>A started <see cref="NodeWebAPIHost"/>.</returns>
        public static async Task<NodeWebAPIHost> CreateAsync(DiGi.Node.WebAPI.Classes.NodeAdminConfiguration? nodeAdminConfiguration = null, bool withSweepService = false, TimeProvider? timeProvider = null, ClientAddressOptions? clientAddressOptions = null, Action<IServiceCollection>? action_Services = null)
        {
            string? directory_Extension = Path.GetDirectoryName(typeof(Modify).Assembly.Location);

            // The committed Node.json switches the service off; the route facts run against one that is on. It is
            // written beside the extension assembly, where NodeServiceState reads it.
            if (!string.IsNullOrWhiteSpace(directory_Extension))
            {
                await File.WriteAllTextAsync(Path.Combine(directory_Extension, "Node.json"), "{ \"Enabled\": true, \"ArtifactsDirectory\": \"artifacts\", \"WorkflowsDirectory\": \"workflows\" }");
            }

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();

            await webApplicationBuilder.Services.InitializeAsync();

            if (!withSweepService)
            {
                ServiceDescriptor serviceDescriptor = webApplicationBuilder.Services.Single(x => x.ImplementationType == typeof(Classes.NodeSweepService));
                _ = webApplicationBuilder.Services.Remove(serviceDescriptor);
            }

            (NodePostgreSQLConverter nodePostgreSQLConverter, bool hasDatabase) = CreateConverter();
            TestUserDirectory testUserDirectory = new();
            SecurityKeyManager securityKeyManager = new();
            securityKeyManager.Add(new SecurityKey());

            TestAccessTokenValidator testAccessTokenValidator = new();
            TestSessionsValidFromProvider testSessionsValidFromProvider = new();

            // Registrations after InitializeAsync win over its fail-closed ones, as another extension's would.
            webApplicationBuilder.Services.AddSingleton(nodePostgreSQLConverter);
            webApplicationBuilder.Services.AddSingleton(testUserDirectory);
            webApplicationBuilder.Services.AddSingleton<DiGi.Node.Interfaces.IUserDirectory>(testUserDirectory);
            webApplicationBuilder.Services.AddSingleton(securityKeyManager);
            webApplicationBuilder.Services.AddSingleton(new TokenRevocationStore());
            webApplicationBuilder.Services.AddSingleton(new SessionValidityStore(testSessionsValidFromProvider));
            webApplicationBuilder.Services.AddSingleton<DiGi.WebAPI.Interfaces.IAccessTokenValidator>(testAccessTokenValidator);
            webApplicationBuilder.Services.AddSingleton<Classes.NodeArtifactDisk>(new TestNodeArtifactDisk());
            if (nodeAdminConfiguration is not null)
            {
                webApplicationBuilder.Services.AddSingleton(nodeAdminConfiguration);
            }

            if (timeProvider is not null)
            {
                webApplicationBuilder.Services.AddSingleton(timeProvider);
            }

            if (clientAddressOptions is not null)
            {
                webApplicationBuilder.Services.AddSingleton(clientAddressOptions);
            }

            action_Services?.Invoke(webApplicationBuilder.Services);

            IMvcBuilder mvcBuilder = webApplicationBuilder.Services.AddControllers();
            _ = mvcBuilder.AddApplicationPart(typeof(Classes.NodeReleaseController).Assembly);

            WebApplication webApplication = webApplicationBuilder.Build();
            if (clientAddressOptions?.TrustedProxies?.FirstOrDefault() is string proxyAddress)
            {
                // The in-memory server has no connection, so the address of the proxy is put on every request.
                System.Net.IPAddress iPAddress = System.Net.IPAddress.Parse(proxyAddress);
                _ = webApplication.Use(async (httpContext, requestDelegate) =>
                {
                    httpContext.Connection.RemoteIpAddress = iPAddress;
                    await requestDelegate(httpContext);
                });
            }

            _ = webApplication.UseAuthentication();
            _ = webApplication.UseAuthorization();
            _ = webApplication.MapControllers();
            await webApplication.StartAsync();

            HttpClient httpClient = webApplication.GetTestClient();
            DiGi.Node.WebAPI.Classes.NodeHeartbeatSignal nodeHeartbeatSignal = webApplication.Services.GetRequiredService<DiGi.Node.WebAPI.Classes.NodeHeartbeatSignal>();
            return new NodeWebAPIHost(webApplication, httpClient, testUserDirectory, nodePostgreSQLConverter, securityKeyManager, nodeHeartbeatSignal, testAccessTokenValidator, testSessionsValidFromProvider, hasDatabase);

            static (NodePostgreSQLConverter, bool) CreateConverter()
            {
                string? directory_UserFiles = Core.xUnit.Query.UserFilesDirectory(typeof(NodeWebAPIHost).Assembly);
                string? path = string.IsNullOrWhiteSpace(directory_UserFiles) ? null : Path.Combine(directory_UserFiles, "Node_WebAPI_PostgreSQL_Test.conf");
                if (path is null || !File.Exists(path) || DiGi.PostgreSQL.Create.PostgreSQLConfigurationFile(path) is not DiGi.PostgreSQL.Classes.PostgreSQLConfigurationFile postgreSQLConfigurationFile || DiGi.PostgreSQL.Create.ConnectionData(postgreSQLConfigurationFile) is not DiGi.PostgreSQL.Classes.ConnectionData connectionData)
                {
                    return (new NodePostgreSQLConverter(null), false);
                }

                return (new NodePostgreSQLConverter(connectionData), true);
            }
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
