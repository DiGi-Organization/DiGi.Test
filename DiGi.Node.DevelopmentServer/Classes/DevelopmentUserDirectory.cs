using DiGi.Node.Classes;
using DiGi.Node.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.DevelopmentServer.Classes
{
    /// <summary>
    /// The accounts of the development server: one, with the same id after every start.
    /// </summary>
    public sealed class DevelopmentUserDirectory : IUserDirectory
    {
        private readonly NodeUser nodeUser = new(Constants.Default.UserId, Constants.Default.Email);

        /// <inheritdoc/>
        public Task<NodeUserResult?> TryGetUserAsync(string? email, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<NodeUserResult?>(new NodeUserResult(string.Equals(email, nodeUser.Email, StringComparison.OrdinalIgnoreCase) ? nodeUser : null));
        }

        /// <inheritdoc/>
        public Task<NodeUserResult?> TryGetUserAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<NodeUserResult?>(new NodeUserResult(userId == nodeUser.UserId ? nodeUser : null));
        }

        /// <inheritdoc/>
        public Task<List<int>?> ExistingUserIdsAsync(IEnumerable<int>? userIds, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<List<int>?>([.. userIds?.Where(x => x == nodeUser.UserId) ?? []]);
        }

        /// <inheritdoc/>
        public Task<bool> IsSharedDataWriterAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(false);
        }

        /// <inheritdoc/>
        public Task<List<NodeAccessToken>?> NodeAccessTokensAsync(int? userId = null, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<List<NodeAccessToken>?>([]);
        }
    }
}
