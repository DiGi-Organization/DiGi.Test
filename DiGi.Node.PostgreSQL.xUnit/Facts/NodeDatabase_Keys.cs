using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a registered pending key keeps its waiting time when the same key is registered again and is replaced with a fresh waiting time by another key, and that a key already registered at another machine is refused without disturbing the pending one.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task SetNodePendingKeyAsync_RegistersAndReplacesThePendingKey()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            DiGi.Node.Classes.Node node = TestNode(nodeUser);
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node, "KEY-A"));
            Guid nodeId = node.Id;

            Assert.True(await npgsqlConnection.SetNodePendingKeyAsync(nodeId, "KEY-B", NodeKeyKind.Software));
            NodeKeyResult? nodeKeyResult = await npgsqlConnection.NodeKeyAsync(nodeId);
            Assert.NotNull(nodeKeyResult);
            Assert.Equal("KEY-B", nodeKeyResult.PendingPublicKey);
            Assert.NotNull(nodeKeyResult.PendingSince);
            DateTimeOffset pendingSince_First = nodeKeyResult.PendingSince!.Value;

            Assert.True(await npgsqlConnection.SetNodePendingKeyAsync(nodeId, "KEY-B", NodeKeyKind.Software));
            NodeKeyResult? nodeKeyResult_Repeated = await npgsqlConnection.NodeKeyAsync(nodeId);
            Assert.NotNull(nodeKeyResult_Repeated);
            Assert.Equal(pendingSince_First, nodeKeyResult_Repeated.PendingSince);

            Assert.True(await npgsqlConnection.SetNodePendingKeyAsync(nodeId, "KEY-C", NodeKeyKind.Software));
            NodeKeyResult? nodeKeyResult_Replaced = await npgsqlConnection.NodeKeyAsync(nodeId);
            Assert.NotNull(nodeKeyResult_Replaced);
            Assert.Equal("KEY-C", nodeKeyResult_Replaced.PendingPublicKey);
            Assert.True(nodeKeyResult_Replaced.PendingSince >= pendingSince_First);

            DiGi.Node.Classes.Node node_Other = TestNode(nodeUser_Other);
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node_Other, "KEY-TAKEN"));
            Assert.True(await npgsqlConnection.SetNodePendingKeyAsync(node_Other.Id, "KEY-TAKEN", NodeKeyKind.Software));
            Assert.False(await npgsqlConnection.SetNodePendingKeyAsync(nodeId, "KEY-TAKEN", NodeKeyKind.Software));
            NodeKeyResult? nodeKeyResult_Refused = await npgsqlConnection.NodeKeyAsync(nodeId);
            Assert.NotNull(nodeKeyResult_Refused);
            Assert.Equal("KEY-C", nodeKeyResult_Refused.PendingPublicKey);
        }

        /// <summary>
        /// Verifies that a confirmed pending key takes over at the confirmation time and ends the sessions of the old key while keeping the sessions of the new one, and that a pending key whose waiting has lapsed is refused.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task ConfirmNodeKeyAsync_PromotesThePendingKeyAndDropsOldKeySessions()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            DiGi.Node.Classes.Node node = TestNode(nodeUser);
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node, "KEY-A"));
            Guid nodeId = node.Id;

            Assert.True(await npgsqlConnection.SetNodePendingKeyAsync(nodeId, "KEY-B", NodeKeyKind.Software));
            Assert.True(await npgsqlConnection.InsertNodeSessionAsync("hash-a", nodeId, DiGi.Node.Query.KeyPublicHash("KEY-A"), DateTimeOffset.UtcNow.AddMinutes(10)));
            Assert.True(await npgsqlConnection.InsertNodeSessionAsync("hash-b", nodeId, DiGi.Node.Query.KeyPublicHash("KEY-B"), DateTimeOffset.UtcNow.AddMinutes(10)));

            DateTimeOffset before_Confirm = DateTimeOffset.UtcNow;
            Assert.True(await npgsqlConnection.ConfirmNodeKeyAsync(nodeId, "KEY-B"));
            DateTimeOffset after_Confirm = DateTimeOffset.UtcNow;

            NodeKeyResult? nodeKeyResult = await npgsqlConnection.NodeKeyAsync(nodeId);
            Assert.NotNull(nodeKeyResult);
            Assert.Equal("KEY-B", nodeKeyResult.PublicKey);
            Assert.Null(nodeKeyResult.PendingPublicKey);
            Assert.Null(nodeKeyResult.PendingSince);
            Assert.NotNull(nodeKeyResult.KeyCreatedAt);
            DateTimeOffset keyCreatedAt = nodeKeyResult.KeyCreatedAt!.Value;
            Assert.True(keyCreatedAt >= before_Confirm && keyCreatedAt <= after_Confirm);

            Assert.Null(await npgsqlConnection.NodeSessionAsync("hash-a"));
            Assert.NotNull(await npgsqlConnection.NodeSessionAsync("hash-b"));

            Assert.True(await npgsqlConnection.SetNodePendingKeyAsync(nodeId, "KEY-D", NodeKeyKind.Software));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET pending_since = now() - interval '8 days' WHERE id = '{nodeId}';");
            Assert.False(await npgsqlConnection.ConfirmNodeKeyAsync(nodeId, "KEY-D"));
            NodeKeyResult? nodeKeyResult_Lapsed = await npgsqlConnection.NodeKeyAsync(nodeId);
            Assert.NotNull(nodeKeyResult_Lapsed);
            Assert.Equal("KEY-B", nodeKeyResult_Lapsed.PublicKey);
        }

        /// <summary>
        /// Verifies that the lapse sweep clears only the pending keys that have waited longer than the grace and returns how many it cleared, leaving the current keys and the younger pending keys alone.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task LapseNodePendingKeysAsync_ClearsOnlyTheLapsedKeys()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId_1 = await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            Guid nodeId_2 = await InsertTestNodeAsync(npgsqlConnection, nodeUser);

            Assert.True(await npgsqlConnection.SetNodePendingKeyAsync(nodeId_1, "KEY-X", NodeKeyKind.Software));
            Assert.True(await npgsqlConnection.SetNodePendingKeyAsync(nodeId_2, "KEY-Y", NodeKeyKind.Software));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET pending_since = now() - interval '8 days' WHERE id = '{nodeId_1}';");

            Assert.Equal(1, await npgsqlConnection.LapseNodePendingKeysAsync());

            NodeKeyResult? nodeKeyResult_1 = await npgsqlConnection.NodeKeyAsync(nodeId_1);
            Assert.NotNull(nodeKeyResult_1);
            Assert.Equal(nodeId_1.ToString("N"), nodeKeyResult_1.PublicKey);
            Assert.Null(nodeKeyResult_1.PendingPublicKey);
            Assert.Null(nodeKeyResult_1.PendingSince);

            NodeKeyResult? nodeKeyResult_2 = await npgsqlConnection.NodeKeyAsync(nodeId_2);
            Assert.NotNull(nodeKeyResult_2);
            Assert.Equal("KEY-Y", nodeKeyResult_2.PendingPublicKey);
        }

        /// <summary>
        /// Verifies that the unused-key sweep removes every machine unseen for ninety days, falling back to its creation time when it was never seen, and leaves the machines that are in use alone.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task RevokeUnusedNodeKeysAsync_RevokesMachinesUnseenForNinetyDays()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid nodeId_Old = await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            Guid nodeId_Fresh = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Other);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET last_seen_at = NULL, created_at = now() - interval '91 days' WHERE id = '{nodeId_Old}';");

            Assert.Equal(1, await npgsqlConnection.RevokeUnusedNodeKeysAsync());

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId_Old}' AND revoked_at IS NOT NULL"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.NodeUnused));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId_Fresh}' AND revoked_at IS NULL"));
        }
    }
}
