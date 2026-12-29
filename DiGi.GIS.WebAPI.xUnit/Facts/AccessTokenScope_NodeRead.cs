using DiGi.GIS.WebAPI.Classes;
using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRead"/> opens a gate that names it and nothing else: with a validator that knows the token for <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRead"/> only, <c>Query.UserEmailAsync</c> - the gate every opted-in route calls, its scope argument is what the route names - resolves the caller for <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRead"/> and answers null for <see cref="DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead"/>, and the routes of <see cref="OrtoAreaController"/> that name <see cref="DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead"/> answer 401 for the same token.
        /// </summary>
        [Fact]
        public async Task AccessTokenScope_NodeRead_Routes()
        {
            SecurityKeyManager securityKeyManager = new();
            _ = securityKeyManager.Generate();
            TokenRevocationStore tokenRevocationStore = new();
            AccessTokenValidator_Fixed_NodeRead accessTokenValidator = new();

            string? email = await Query.UserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), accessTokenValidator, "Bearer digi_pat_known", DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);
            Assert.Equal("reviewer@example.com", email);

            Assert.Null(await Query.UserEmailAsync(securityKeyManager, tokenRevocationStore, CreateSessionValidityStore(), accessTokenValidator, "Bearer digi_pat_known", DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead));

            string path = OrtoAreaConfigurationFilePath();

            try
            {
                using GISWebAPIConfigurationFileWatcher gISWebAPIConfigurationFileWatcher = new(path);

                OrtoAreaController controller = CreateOrtoAreaController_AccessToken(gISWebAPIConfigurationFileWatcher, "Bearer digi_pat_known", accessTokenValidator);
                Assert.IsType<UnauthorizedResult>(await controller.AreasAsync());
                Assert.IsType<UnauthorizedResult>(await controller.LabelsExportAsync(null, null, null, null));
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        /// <summary>
        /// A validator that knows one token, <c>digi_pat_known</c>, for <see cref="DiGi.WebAPI.Constants.AccessTokenScope.NodeRead"/> only.
        /// </summary>
        private sealed class AccessTokenValidator_Fixed_NodeRead : DiGi.WebAPI.Interfaces.IAccessTokenValidator
        {
            public Task<string?> EmailAsync(string? authorizationHeader, string scope, CancellationToken cancellationToken = default)
            {
                string? email = authorizationHeader == "Bearer digi_pat_known" && scope == DiGi.WebAPI.Constants.AccessTokenScope.NodeRead ? "reviewer@example.com" : null;
                return Task.FromResult(email);
            }

            public Task<DiGi.WebAPI.Classes.AccessTokenIdentity?> IdentityAsync(string? authorizationHeader, IReadOnlyCollection<string> scopes, CancellationToken cancellationToken = default)
            {
                return Task.FromResult<DiGi.WebAPI.Classes.AccessTokenIdentity?>(null);
            }
        }
    }
}
