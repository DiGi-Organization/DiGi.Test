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
        /// Builds a pairing request as the tray sends it: a fresh device code, the standard FACT machine with the reported hardware, and a public key text.
        /// </summary>
        /// <param name="publicKey">The public key text the tray registers with.</param>
        /// <param name="expiresAt">When the codes stop being valid, or null for ten minutes from now.</param>
        /// <param name="userCode">The eight characters typed by the user, or null for a fresh draw (the column is unique, so two pairings in one fact need two codes).</param>
        /// <returns>The pairing request.</returns>
        private static NodePairing TestNodePairing(string publicKey, DateTimeOffset? expiresAt = null, string? userCode = null)
        {
            return new(
                Guid.NewGuid().ToString("N"),
                userCode ?? Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant(),
                "FACT-PAIRING",
                "Windows 11",
                "1.0.0",
                TestNodeSpecification(),
                "PL",
                publicKey,
                NodeKeyKind.Software,
                expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                null,
                null,
                null,
                null,
                null);
        }

        /// <summary>
        /// Verifies that approving a pairing creates the machine with the reported key, name and hardware, marks the pairing row the tray polls, and gives the approving account one accepted owner grant with a pairing event.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task ApproveNodePairingAsync_CreatesTheApprovedMachine()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodePairing nodePairing = TestNodePairing("FACT-KEY-1");

            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing));

            NodeApproveResult nodeApproveResult = await npgsqlConnection.ApproveNodePairingAsync(nodePairing, nodeUser, null, null);
            Assert.Equal(NodeApproveOutcome.Approved, nodeApproveResult.Outcome);
            Assert.NotNull(nodeApproveResult.NodeId);
            Guid nodeId = nodeApproveResult.NodeId!.Value;

            Assert.Equal("FACT-KEY-1", await ScalarAsync(npgsqlConnection, $"SELECT public_key FROM {TableName.Node} WHERE id = '{nodeId}'"));
            Assert.Equal("FACT-PAIRING", await ScalarAsync(npgsqlConnection, $"SELECT machine_name FROM {TableName.Node} WHERE id = '{nodeId}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId}' AND display_name IS NULL"));
            Assert.NotNull(await ScalarAsync(npgsqlConnection, $"SELECT specification_at FROM {TableName.Node} WHERE id = '{nodeId}'"));

            DiGi.Node.Classes.Node? node_Stored = await npgsqlConnection.NodeAsync(nodeId);
            Assert.NotNull(node_Stored);
            NodeSpecification? specification = node_Stored.Specification;
            Assert.NotNull(specification);
            Assert.Equal("Test CPU", specification.Cpu?.Model);
            Assert.Equal(65536, specification.MemoryMiB);
            Assert.Equal(3, specification.Gpus?.Count);
            Assert.Equal(26100, specification.OsBuild);
            Assert.False(specification.HasBattery);

            NodePairing? nodePairing_Stored = await npgsqlConnection.NodePairingByDeviceCodeAsync(nodePairing.DeviceCodeHash);
            Assert.NotNull(nodePairing_Stored);
            Assert.Equal(nodeUser.UserId, nodePairing_Stored.ApprovedUserId);
            Assert.Equal(nodeUser.Email, nodePairing_Stored.ApprovedEmail);
            Assert.Equal(nodeId, nodePairing_Stored.NodeId);

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId}' AND role = 1 AND allow_write AND accepted_at IS NOT NULL"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.NodePaired));
        }

        /// <summary>
        /// Verifies that at the machine limit of the account a pairing without a machine to replace answers LimitReached, while a fresh pairing naming one of the ten is approved and the count of the account does not move.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task ApproveNodePairingAsync_MachineLimitReachedOrReplaced()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId_Replaced = await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            for (int index = 0; index < 9; index++)
            {
                await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            }

            NodePairing nodePairing_Limit = TestNodePairing("FACT-KEY-2A");
            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing_Limit));
            Assert.Equal(NodeApproveOutcome.LimitReached, (await npgsqlConnection.ApproveNodePairingAsync(nodePairing_Limit, nodeUser, null, null)).Outcome);

            NodePairing nodePairing_Replace = TestNodePairing("FACT-KEY-2B");
            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing_Replace));
            NodeApproveResult nodeApproveResult = await npgsqlConnection.ApproveNodePairingAsync(nodePairing_Replace, nodeUser, null, nodeId_Replaced);
            Assert.Equal(NodeApproveOutcome.Approved, nodeApproveResult.Outcome);

            Assert.Equal("10", await CountAsync(npgsqlConnection, TableName.Node, $"user_id = {nodeUser.UserId} AND revoked_at IS NULL"));
        }

        /// <summary>
        /// Verifies that approving a pairing with a machine of another account answers NotFound and changes nothing: no machine is created and the pairing row still waits unapproved.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task ApproveNodePairingAsync_ReplacingAMachineOfAnotherAccountChangesNothing()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertTestNodeAsync(npgsqlConnection, nodeUser);

            NodePairing nodePairing = TestNodePairing("FACT-KEY-3");
            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing));

            NodeApproveResult nodeApproveResult = await npgsqlConnection.ApproveNodePairingAsync(nodePairing, nodeUser_Other, null, nodeId);
            Assert.Equal(NodeApproveOutcome.NotFound, nodeApproveResult.Outcome);

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId}' AND revoked_at IS NULL"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId}' AND role = 1 AND revoked_at IS NULL"));

            NodePairing? nodePairing_Stored = await npgsqlConnection.NodePairingByDeviceCodeAsync(nodePairing.DeviceCodeHash);
            Assert.NotNull(nodePairing_Stored);
            Assert.Null(nodePairing_Stored.NodeId);
        }

        /// <summary>
        /// Verifies that a replacement revokes the old machine and hands its display name, its recorded history and every active grant to the new one, with no approval given at the old machine travelling, and cancels the jobs that named the old machine.
        /// <para>The machine's own pairing event is removed before the recorded one is added, so the travel of exactly the two recorded events can be counted.</para>
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task ApproveNodePairingAsync_ReplacesTheOldMachine()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid nodeId_Old = await InsertTestNodeAsync(npgsqlConnection, nodeUser);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET display_name = 'OLD-DISPLAY' WHERE id = '{nodeId_Old}';");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.NodeAccess} (id, node_id, user_id, email, role, accepted_at, approved_at_node) VALUES (gen_random_uuid(), '{nodeId_Old}', {nodeUser_Other.UserId}, '{nodeUser_Other.Email}', 2, '2026-03-04 05:06:07.890+00', now());");
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Event} WHERE node_id = '{nodeId_Old}';");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Event} (id, recipient_user_id, recipient_email, type, severity, actor, node_id) VALUES (gen_random_uuid(), {nodeUser.UserId}, '{nodeUser.Email}', {(int)NodeEventType.NodeOffline}, {(int)NodeEventSeverity.Notice}, {(int)NodeEventActor.System}, '{nodeId_Old}');");
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId_Old);

            NodePairing nodePairing = TestNodePairing("FACT-KEY-4");
            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing));

            NodeApproveResult nodeApproveResult = await npgsqlConnection.ApproveNodePairingAsync(nodePairing, nodeUser, null, nodeId_Old);
            Assert.Equal(NodeApproveOutcome.Approved, nodeApproveResult.Outcome);
            Assert.NotNull(nodeApproveResult.NodeId);
            Guid nodeId_New = nodeApproveResult.NodeId!.Value;

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId_Old}' AND revoked_at IS NOT NULL"));
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId_New}' AND revoked_at IS NULL AND approved_at_node IS NULL"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId_Old}' AND revoked_at IS NULL"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event, $"node_id = '{nodeId_Old}'"));
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.Event, $"node_id = '{nodeId_New}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"type = {(int)NodeEventType.NodeReplaced} AND severity = {(int)NodeEventSeverity.Security} AND recipient_user_id = {nodeUser.UserId}"));

            DiGi.Node.Classes.Node? node_New = await npgsqlConnection.NodeAsync(nodeId_New);
            Assert.NotNull(node_New);
            Assert.Equal("OLD-DISPLAY", node_New.DisplayName);

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId}' AND status = {(int)NodeJobStatus.Canceled} AND reason = {(int)NodeJobReason.NodeDeleted}"));
        }

        /// <summary>
        /// Verifies that approving a pairing without a machine to replace leaves every other machine of the account untouched: its owner grant and its recorded history stay where they are.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task ApproveNodePairingAsync_WithoutReplacementChangesNothing()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId_Old = await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Event} (id, recipient_user_id, recipient_email, type, severity, actor, node_id) VALUES (gen_random_uuid(), {nodeUser.UserId}, '{nodeUser.Email}', {(int)NodeEventType.NodeOffline}, {(int)NodeEventSeverity.Notice}, {(int)NodeEventActor.System}, '{nodeId_Old}');");

            NodePairing nodePairing = TestNodePairing("FACT-KEY-5");
            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing));

            NodeApproveResult nodeApproveResult = await npgsqlConnection.ApproveNodePairingAsync(nodePairing, nodeUser, null, null);
            Assert.Equal(NodeApproveOutcome.Approved, nodeApproveResult.Outcome);
            Assert.NotNull(nodeApproveResult.NodeId);
            Guid nodeId_New = nodeApproveResult.NodeId!.Value;

            Assert.NotEqual(nodeId_Old, nodeId_New);
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId_Old}' AND revoked_at IS NULL"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId_Old}' AND role = 1 AND revoked_at IS NULL"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"node_id = '{nodeId_Old}' AND type = {(int)NodeEventType.NodeOffline}"));
        }

        /// <summary>
        /// Verifies that a pairing row is used once and that an expired one is refused: a second approval of the same row answers NotFound and creates nothing.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task ApproveNodePairingAsync_PairingRowIsSingleUseAndExpires()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodePairing nodePairing_X = TestNodePairing("FACT-KEY-6");
            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing_X));

            NodeApproveResult nodeApproveResult = await npgsqlConnection.ApproveNodePairingAsync(nodePairing_X, nodeUser, null, null);
            Assert.Equal(NodeApproveOutcome.Approved, nodeApproveResult.Outcome);
            Assert.Equal(NodeApproveOutcome.NotFound, (await npgsqlConnection.ApproveNodePairingAsync(nodePairing_X, nodeUser, null, null)).Outcome);
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node));

            NodePairing nodePairing_Y = TestNodePairing("FACT-KEY-6B", DateTimeOffset.UtcNow.AddMinutes(-1));
            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing_Y));
            Assert.Equal(NodeApproveOutcome.NotFound, (await npgsqlConnection.ApproveNodePairingAsync(nodePairing_Y, nodeUser, null, null)).Outcome);
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node));
        }

        /// <summary>
        /// Verifies that the hardware reported in a pairing request reads back through the pairing row field by field.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairing_HardwareReadsBack()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodePairing nodePairing = TestNodePairing("FACT-KEY-12");
            Assert.True(await npgsqlConnection.InsertNodePairingAsync(nodePairing));

            NodePairing? nodePairing_Stored = await npgsqlConnection.NodePairingByDeviceCodeAsync(nodePairing.DeviceCodeHash);
            Assert.NotNull(nodePairing_Stored);
            NodeSpecification? hardware = nodePairing_Stored.Hardware;
            Assert.NotNull(hardware);
            Assert.Equal("Test CPU", hardware.Cpu?.Model);
            Assert.Equal(65536, hardware.MemoryMiB);
            Assert.Equal(3, hardware.Gpus?.Count);
            Assert.Equal(26100, hardware.OsBuild);
            Assert.False(hardware.HasBattery);
        }
    }
}
