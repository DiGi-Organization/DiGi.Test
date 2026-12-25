using DiGi.WebAPI.Classes;
using DiGi.WebAPI.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    /// <summary>
    /// The personal access token validator of the facts: the tokens a fact issues, each for one account and one scope, so the routes that accept a token can be told from the ones that refuse it.
    /// </summary>
    public sealed class TestAccessTokenValidator : IAccessTokenValidator
    {
        private readonly ConcurrentDictionary<string, AccessTokenIdentity> accessTokens = [];

        /// <summary>
        /// Issues a token of the account for one scope.
        /// </summary>
        /// <param name="email">The account.</param>
        /// <param name="scope">The only scope the token is good for.</param>
        /// <returns>The token, as it travels after <c>Bearer</c>.</returns>
        public string Issue(string email, string scope)
        {
            string result = $"digi_pat_{Guid.NewGuid():N}";
            accessTokens[result] = new AccessTokenIdentity(email, Guid.NewGuid(), "xUnit", scope);
            return result;
        }

        /// <summary>
        /// Gets what the validator knows about a token it issued.
        /// </summary>
        /// <param name="accessToken">The token.</param>
        /// <returns>The account, the id, the name and the scope of the token.</returns>
        public AccessTokenIdentity Identity(string accessToken)
        {
            return accessTokens[accessToken];
        }

        /// <inheritdoc/>
        public Task<string?> EmailAsync(string? authorizationHeader, string scope, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Identity(authorizationHeader, [scope])?.Email);
        }

        /// <inheritdoc/>
        public Task<AccessTokenIdentity?> IdentityAsync(string? authorizationHeader, IReadOnlyCollection<string> scopes, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Identity(authorizationHeader, scopes));
        }

        private AccessTokenIdentity? Identity(string? authorizationHeader, IReadOnlyCollection<string> scopes)
        {
            const string prefix = "Bearer ";
            if (authorizationHeader is null || !authorizationHeader.StartsWith(prefix, StringComparison.Ordinal) || !accessTokens.TryGetValue(authorizationHeader[prefix.Length..], out AccessTokenIdentity? result) || !scopes.Contains(result.Scope, StringComparer.Ordinal))
            {
                return null;
            }

            return result;
        }
    }
}
