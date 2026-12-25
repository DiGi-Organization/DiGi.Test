using DiGi.Node.Classes;
using DiGi.Node.Interfaces;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    /// <summary>
    /// The user directory of the facts, over the <c>users</c> table of the test user database. It creates the accounts a fact needs and deletes them when it is disposed.
    /// </summary>
    public sealed class TestUserDirectory : IUserDirectory, IAsyncDisposable
    {
        private readonly ConnectionData connectionData;
        private readonly List<int> userIds = [];

        /// <summary>
        /// Initializes a new instance of the <see cref="TestUserDirectory"/> class.
        /// </summary>
        /// <param name="connectionData">The connection to the test user database.</param>
        public TestUserDirectory(ConnectionData connectionData)
        {
            this.connectionData = connectionData;
        }

        /// <summary>
        /// Gets or sets a value indicating whether the directory answers as if the user database could not be read.
        /// </summary>
        public bool IsUnreadable { get; set; }

        /// <summary>
        /// Gets the active personal access tokens of the node scopes a fact registers.
        /// </summary>
        public List<NodeAccessToken> NodeAccessTokens { get; } = [];

        /// <summary>
        /// Gets the accounts that may write shared data.
        /// </summary>
        public HashSet<int> SharedDataWriterUserIds { get; } = [];

        /// <summary>
        /// Creates an account with an email of its own.
        /// </summary>
        /// <returns>The account.</returns>
        public async Task<NodeUser> CreateUserAsync()
        {
            string email = $"node-fact-{Guid.NewGuid():N}@example.test";

            await using NpgsqlConnection npgsqlConnection = await OpenAsync();
            await using NpgsqlCommand npgsqlCommand = new("INSERT INTO users (email) VALUES (@email) RETURNING id;", npgsqlConnection);
            npgsqlCommand.Parameters.Add(new NpgsqlParameter("email", NpgsqlDbType.Text) { Value = email });

            int userId = System.Convert.ToInt32(await npgsqlCommand.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            userIds.Add(userId);

            return new NodeUser(userId, email);
        }

        /// <summary>
        /// Changes the email of an account.
        /// </summary>
        /// <param name="userId">The account.</param>
        /// <returns>The new email.</returns>
        public async Task<string> ChangeEmailAsync(int userId)
        {
            string email = $"node-fact-{Guid.NewGuid():N}@example.test";

            await using NpgsqlConnection npgsqlConnection = await OpenAsync();
            await using NpgsqlCommand npgsqlCommand = new("UPDATE users SET email = @email WHERE id = @id;", npgsqlConnection);
            npgsqlCommand.Parameters.Add(new NpgsqlParameter("email", NpgsqlDbType.Text) { Value = email });
            npgsqlCommand.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Integer) { Value = userId });
            Assert.Equal(1, await npgsqlCommand.ExecuteNonQueryAsync());

            return email;
        }

        /// <summary>
        /// Deletes accounts.
        /// </summary>
        /// <param name="ids">The accounts.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        public async Task DeleteUsersAsync(params int[] ids)
        {
            await using NpgsqlConnection npgsqlConnection = await OpenAsync();
            await using NpgsqlCommand npgsqlCommand = new("DELETE FROM users WHERE id = ANY(@ids);", npgsqlConnection);
            npgsqlCommand.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = ids });
            await npgsqlCommand.ExecuteNonQueryAsync();
        }

        /// <inheritdoc/>
        public async Task<NodeUserResult?> TryGetUserAsync(string? email, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            if (IsUnreadable || email is null)
            {
                return null;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenAsync();
            await using NpgsqlCommand npgsqlCommand = new("SELECT id FROM users WHERE email = @email;", npgsqlConnection);
            npgsqlCommand.Parameters.Add(new NpgsqlParameter("email", NpgsqlDbType.Text) { Value = email });

            return new NodeUserResult(await npgsqlCommand.ExecuteScalarAsync(cancellationToken) is int userId ? new NodeUser(userId, email) : null);
        }

        /// <inheritdoc/>
        public async Task<NodeUserResult?> TryGetUserAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            if (IsUnreadable)
            {
                return null;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenAsync();
            await using NpgsqlCommand npgsqlCommand = new("SELECT email FROM users WHERE id = @id;", npgsqlConnection);
            npgsqlCommand.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Integer) { Value = userId });

            return new NodeUserResult(await npgsqlCommand.ExecuteScalarAsync(cancellationToken) is string email ? new NodeUser(userId, email) : null);
        }

        /// <inheritdoc/>
        public async Task<List<int>?> ExistingUserIdsAsync(IEnumerable<int>? userIds, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            if (IsUnreadable || userIds is null)
            {
                return null;
            }

            await using NpgsqlConnection npgsqlConnection = await OpenAsync();
            await using NpgsqlCommand npgsqlCommand = new("SELECT id FROM users WHERE id = ANY(@ids);", npgsqlConnection);
            npgsqlCommand.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = userIds.ToArray() });

            List<int> result = [];
            await using NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync(cancellationToken);
            while (await npgsqlDataReader.ReadAsync(cancellationToken))
            {
                result.Add(npgsqlDataReader.GetInt32(0));
            }

            return result;
        }

        /// <inheritdoc/>
        public Task<bool> IsSharedDataWriterAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(!IsUnreadable && SharedDataWriterUserIds.Contains(userId));
        }

        /// <inheritdoc/>
        public Task<List<NodeAccessToken>?> NodeAccessTokensAsync(int? userId = null, int commandTimeout = 30, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<List<NodeAccessToken>?>(IsUnreadable ? null : [.. NodeAccessTokens.Where(x => userId is null || x.UserId == userId)]);
        }

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            if (userIds.Count != 0)
            {
                await DeleteUsersAsync([.. userIds]);
            }
        }

        private async Task<NpgsqlConnection> OpenAsync()
        {
            NpgsqlConnection? result = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData);
            Assert.NotNull(result);
            await result.OpenAsync();

            return result;
        }
    }
}
