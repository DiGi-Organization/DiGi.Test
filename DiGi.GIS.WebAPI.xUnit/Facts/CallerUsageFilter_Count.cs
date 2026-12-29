using DiGi.GIS.WebAPI.Classes;
using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <see cref="CallerUsageFilter"/> counts a request of a GIS route under the account of the caller, with the bytes the caller received, and leaves status and body as they are without it.
        /// </summary>
        [MediumFact]
        public async Task CallerUsageFilter_Count()
        {
            string path = OrtoAreaConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);
                CallerUsageCounter callerUsageCounter = new(TimeSpan.FromHours(1));

                (HttpStatusCode StatusCode, byte[] Body) plain = await Response_CallerUsageFilter(gISWebAPIConfigurationFileWatcher, null, "Bearer digi_pat_known");
                (HttpStatusCode StatusCode, byte[] Body) counted = await Response_CallerUsageFilter(gISWebAPIConfigurationFileWatcher, callerUsageCounter, "Bearer digi_pat_known");

                Assert.NotEmpty(counted.Body);
                Assert.Equal(plain.StatusCode, counted.StatusCode);
                Assert.Equal(plain.Body, counted.Body);

                CallerUsage callerUsage = Assert.Single(callerUsageCounter.Take());
                Assert.Equal("counted@example.com", callerUsage.Caller);
                Assert.Equal("gis/OrtoArea/areas", callerUsage.Route, ignoreCase: true);
                Assert.Equal(1, callerUsage.Requests);
                Assert.Equal(counted.Body.Length, callerUsage.Bytes);

                // A refused request is counted too, and nothing about the refusal changes.
                (HttpStatusCode StatusCode, byte[] Body) refused = await Response_CallerUsageFilter(gISWebAPIConfigurationFileWatcher, callerUsageCounter, null);
                Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
                Assert.StartsWith("anonymous ", Assert.Single(callerUsageCounter.Take()).Caller);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        private static async Task<(HttpStatusCode StatusCode, byte[] Body)> Response_CallerUsageFilter(GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher, CallerUsageCounter? callerUsageCounter, string? authorizationHeader)
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();

            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();

            builder.Services.AddControllers().AddApplicationPart(typeof(OrtoAreaController).Assembly);
            builder.Services.AddSingleton(gISWebAPIConfigurationFileWatcher);
            builder.Services.AddSingleton<DiGi.WebAPI.Interfaces.IAccessTokenValidator>(new AccessTokenValidator_CallerUsage());
            builder.Services.AddSingleton(securityKeyManager);

            // The controller asks for these; without a connection none of them reaches a database.
            builder.Services.AddSingleton(new PostgreSQL.Classes.Building2DPostgreSQLConverter(null));
            builder.Services.AddSingleton(new PostgreSQL.Classes.OrtoAreaImagePostgreSQLConverter(null));
            builder.Services.AddSingleton(new PostgreSQL.Classes.OrtoAreaLabelPostgreSQLConverter(null));
            builder.Services.AddSingleton(new PostgreSQL.Classes.OrtoAreaObjectPostgreSQLConverter(null));
            builder.Services.AddSingleton(new PostgreSQL.Classes.OrtoAreaPostgreSQLConverter(null));
            builder.Services.AddSingleton(new PostgreSQL.Classes.OrtoSheetPostgreSQLConverter(null));
            if (callerUsageCounter is not null)
            {
                builder.Services.AddSingleton(callerUsageCounter);
                builder.Services.Configure<MvcOptions>(mvcOptions => mvcOptions.Filters.Add(new CallerUsageFilter(DiGi.WebAPI.Create.ClientAddressOptions())));
            }

            await using WebApplication webApplication = builder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, "gis/ortoarea/areas");
            if (authorizationHeader is not null)
            {
                httpRequestMessage.Headers.TryAddWithoutValidation("Authorization", authorizationHeader);
            }

            using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);
            return (httpResponseMessage.StatusCode, await httpResponseMessage.Content.ReadAsByteArrayAsync());
        }

        private sealed class AccessTokenValidator_CallerUsage : DiGi.WebAPI.Interfaces.IAccessTokenValidator
        {
            public Task<string?> EmailAsync(string? authorizationHeader, string scope, CancellationToken cancellationToken = default)
            {
                string? email = authorizationHeader == "Bearer digi_pat_known" && scope == DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead ? "counted@example.com" : null;
                return Task.FromResult(email);
            }

            public Task<AccessTokenIdentity?> IdentityAsync(string? authorizationHeader, IReadOnlyCollection<string> scopes, CancellationToken cancellationToken = default)
            {
                AccessTokenIdentity? result = authorizationHeader == "Bearer digi_pat_known" ? new AccessTokenIdentity("counted@example.com", Guid.Empty, null, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead) : null;
                return Task.FromResult(result);
            }
        }
    }
}
