using DiGi.Node.Classes;
using DiGi.Node.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    /// <summary>
    /// The user directory of the facts: the accounts a fact creates, held in memory, so the routes that need an account can be tested without the user database. It can also answer as unreadable, the way the production seam denies.
    /// </summary>
    public sealed class TestUserDirectory : IUserDirectory
    {
        private readonly ConcurrentDictionary<int, NodeUser> nodeUsers = [];

        /// <summary>
        /// Gets or sets a value indicating whether the directory answers as if the user database could not be read.
        /// </summary>
        public bool IsUnreadable { get; set; }

        /// <summary>
        /// Gets the active personal access tokens of the node scopes a fact registers.
        /// </summary>
        public List<NodeAccessToken> NodeAccessTokens { get; } = [];

        /// <summary>
        /// Gets the accounts whose switch "May write shared data" is off.
        /// </summary>
        public HashSet<int> UserIds_WithoutSharedData { get; } = [];

        /// <summary>
        /// Creates an account with an email of its own.
        /// </summary>
        /// <returns>The account.</returns>
        public NodeUser CreateUser()
        {
            NodeUser nodeUser = new(Random.Shared.Next(1, int.MaxValue), $"node-webapi-fact-{Guid.NewGuid():N}@example.test");
            nodeUsers[nodeUser.UserId] = nodeUser;
            return nodeUser;
        }

        /// <summary>
        /// Adds an account that exists in another directory, as the user database of a restarted host still holds it.
        /// </summary>
        /// <param name="nodeUser">The account.</param>
        public void Add(NodeUser nodeUser)
        {
            nodeUsers[nodeUser.UserId] = nodeUser;
        }

        /// <summary>
        /// Removes an account, as a deleted account would disappear.
        /// </summary>
        /// <param name="userId">The account.</param>
        public void RemoveUser(int userId)
        {
            nodeUsers.TryRemove(userId, out _);
        }

        /// <inheritdoc/>
        public Task<NodeUserResult?> TryGetUserAsync(string? email, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            if (IsUnreadable)
            {
                return Task.FromResult<NodeUserResult?>(null);
            }

            return Task.FromResult<NodeUserResult?>(new NodeUserResult(nodeUsers.Values.FirstOrDefault(x => string.Equals(x.Email, email, StringComparison.OrdinalIgnoreCase))));
        }

        /// <inheritdoc/>
        public Task<NodeUserResult?> TryGetUserAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            if (IsUnreadable)
            {
                return Task.FromResult<NodeUserResult?>(null);
            }

            return Task.FromResult<NodeUserResult?>(new NodeUserResult(nodeUsers.TryGetValue(userId, out NodeUser? nodeUser) ? nodeUser : null));
        }

        /// <inheritdoc/>
        public Task<List<int>?> ExistingUserIdsAsync(IEnumerable<int>? userIds, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            if (IsUnreadable)
            {
                return Task.FromResult<List<int>?>(null);
            }

            return Task.FromResult<List<int>?>(userIds is null ? [] : [.. userIds.Where(nodeUsers.ContainsKey)]);
        }

        /// <inheritdoc/>
        public Task<bool> IsSharedDataWriterAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(!IsUnreadable && nodeUsers.ContainsKey(userId) && !UserIds_WithoutSharedData.Contains(userId));
        }

        /// <inheritdoc/>
        public Task<List<NodeAccessToken>?> NodeAccessTokensAsync(int? userId = null, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<List<NodeAccessToken>?>(IsUnreadable ? null : [.. NodeAccessTokens.Where(x => userId is null || x.UserId == userId)]);
        }
    }
}
