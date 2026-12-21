using DiGi.WebAPI.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    /// <summary>
    /// The personal access token validator of the facts: the tokens a fact issues, each for one account and one scope, so the routes that accept a token can be told from the ones that refuse it.
    /// </summary>
    public sealed class TestAccessTokenValidator : IAccessTokenValidator
    {
        private readonly ConcurrentDictionary<string, (string Email, string Scope)> accessTokens = [];

        /// <summary>
        /// Issues a token of the account for one scope.
        /// </summary>
        /// <param name="email">The account.</param>
        /// <param name="scope">The only scope the token is good for.</param>
        /// <returns>The token, as it travels after <c>Bearer</c>.</returns>
        public string Issue(string email, string scope)
        {
            string result = $"digi_pat_{Guid.NewGuid():N}";
            accessTokens[result] = (email, scope);
            return result;
        }

        /// <inheritdoc/>
        public Task<string?> EmailAsync(string? authorizationHeader, string scope, CancellationToken cancellationToken = default)
        {
            const string prefix = "Bearer ";
            if (authorizationHeader is null || !authorizationHeader.StartsWith(prefix, StringComparison.Ordinal) || !accessTokens.TryGetValue(authorizationHeader[prefix.Length..], out (string Email, string Scope) accessToken) || !string.Equals(accessToken.Scope, scope, StringComparison.Ordinal))
            {
                return Task.FromResult<string?>(null);
            }

            return Task.FromResult<string?>(accessToken.Email);
        }
    }
}
