using DiGi.GIS.WebAPI.Classes;
using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a personal access token opens exactly the two export routes of <see cref="OrtoAreaController"/> - <c>areas</c> and <c>labelsexport</c> - and nothing else: with a validator that knows the token for <see cref="DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead"/>, both routes pass the gate (their connection-less converters then answer 500, never 401), while every other read and write of the controller still answers 401. A token the validator does not know, and a host without the validator, answer 401 on the export routes too.
        /// </summary>
        [Fact]
        public async Task OrtoAreaController_AccessToken()
        {
            string path = OrtoAreaConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);

                OrtoAreaController controller = CreateOrtoAreaController_AccessToken(gISWebAPIConfigurationFileWatcher, "Bearer digi_pat_known", new AccessTokenValidator_Fixed());

                Assert.Equal(StatusCodes.Status500InternalServerError, Assert.IsType<ObjectResult>(await controller.AreasAsync()).StatusCode);
                Assert.Equal(StatusCodes.Status500InternalServerError, Assert.IsType<ObjectResult>(await controller.LabelsExportAsync(null, null, null, null)).StatusCode);

                Assert.IsType<UnauthorizedResult>(await controller.AvailableYearsByBoundingBoxAsync(0, 0, 100, 100));
                Assert.IsType<UnauthorizedResult>(await controller.ImageByBoundingBoxAsync(0, 0, 100, 100, 2020));
                Assert.IsType<UnauthorizedResult>(await controller.AreaByBoundingBoxAsync(0, 0, 100, 100));
                Assert.IsType<UnauthorizedResult>(await controller.CreateObjectAsync(null));
                Assert.IsType<UnauthorizedResult>(await controller.RemoveObjectAsync(0, 0, 100, 100, null));
                Assert.IsType<UnauthorizedResult>(await controller.LabelsByBoundingBoxAsync(0, 0, 100, 100));
                Assert.IsType<UnauthorizedResult>(await controller.SetLabelAsync(null));

                OrtoAreaController controller_Unknown = CreateOrtoAreaController_AccessToken(gISWebAPIConfigurationFileWatcher, "Bearer digi_pat_unknown", new AccessTokenValidator_Fixed());
                Assert.IsType<UnauthorizedResult>(await controller_Unknown.AreasAsync());
                Assert.IsType<UnauthorizedResult>(await controller_Unknown.LabelsExportAsync(null, null, null, null));

                OrtoAreaController controller_NoValidator = CreateOrtoAreaController_AccessToken(gISWebAPIConfigurationFileWatcher, "Bearer digi_pat_known", null);
                Assert.IsType<UnauthorizedResult>(await controller_NoValidator.AreasAsync());
                Assert.IsType<UnauthorizedResult>(await controller_NoValidator.LabelsExportAsync(null, null, null, null));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        private static OrtoAreaController CreateOrtoAreaController_AccessToken(GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher, string authorizationHeader, DiGi.WebAPI.Interfaces.IAccessTokenValidator? accessTokenValidator)
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();

            DefaultHttpContext httpContext = new();
            httpContext.Request.Headers.Authorization = authorizationHeader;

            OrtoAreaController controller = new(
                gISWebAPIConfigurationFileWatcher,
                new PostgreSQL.Classes.Building2DPostgreSQLConverter(null),
                new PostgreSQL.Classes.OrtoAreaImagePostgreSQLConverter(null),
                new PostgreSQL.Classes.OrtoAreaLabelPostgreSQLConverter(null),
                new PostgreSQL.Classes.OrtoAreaObjectPostgreSQLConverter(null),
                new PostgreSQL.Classes.OrtoAreaPostgreSQLConverter(null),
                new PostgreSQL.Classes.OrtoSheetPostgreSQLConverter(null),
                securityKeyManager,
                new TokenRevocationStore(),
                accessTokenValidator: accessTokenValidator,
                sessionValidityStore: CreateSessionValidityStore());

            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

            return controller;
        }

        /// <summary>
        /// A validator that knows one token, <c>digi_pat_known</c>, for <see cref="DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead"/> only.
        /// </summary>
        private sealed class AccessTokenValidator_Fixed : DiGi.WebAPI.Interfaces.IAccessTokenValidator
        {
            public Task<string?> EmailAsync(string? authorizationHeader, string scope, CancellationToken cancellationToken = default)
            {
                string? email = authorizationHeader == "Bearer digi_pat_known" && scope == DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead ? "reviewer@example.com" : null;
                return Task.FromResult(email);
            }

            public Task<DiGi.WebAPI.Classes.AccessTokenIdentity?> IdentityAsync(string? authorizationHeader, IReadOnlyCollection<string> scopes, CancellationToken cancellationToken = default)
            {
                return Task.FromResult<DiGi.WebAPI.Classes.AccessTokenIdentity?>(null);
            }
        }
    }
}
