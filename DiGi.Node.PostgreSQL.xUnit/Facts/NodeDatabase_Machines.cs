using DiGi.Node.Classes;
using DiGi.Node.Enums;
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
        /// Verifies that removing a machine revokes its grants, clears its default badge, deletes its sessions and cancels only the jobs that name it, and that the removal is idempotent with an unknown machine answered as false.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task RevokeNodeAsync_EndsGrantsSessionsAndJobs()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            DiGi.Node.Classes.Node node = TestNode(nodeUser);
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node, "KEY-A"));
            Guid nodeId = node.Id;
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);

            Assert.True(await npgsqlConnection.SetNodeDefaultAsync(nodeId, nodeUser.UserId, true));
            Assert.True(await npgsqlConnection.InsertNodeSessionAsync("hash-a", nodeId, DiGi.Node.Query.KeyPublicHash("KEY-A"), DateTimeOffset.UtcNow.AddMinutes(10)));
            Assert.True(await npgsqlConnection.InsertNodeSessionAsync("hash-b", nodeId, DiGi.Node.Query.KeyPublicHash("KEY-A"), DateTimeOffset.UtcNow.AddMinutes(10)));
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid jobId_Wider = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            Assert.True(await npgsqlConnection.RevokeNodeAsync(nodeId, NodeEventType.NodeRemoved, NodeEventSeverity.Security, NodeEventActor.User, NodeJobReason.NodeDeleted));
            Assert.True(await npgsqlConnection.RevokeNodeAsync(nodeId, NodeEventType.NodeRemoved, NodeEventSeverity.Security, NodeEventActor.User, NodeJobReason.NodeDeleted));
            Assert.False(await npgsqlConnection.RevokeNodeAsync(Guid.NewGuid(), NodeEventType.NodeRemoved, NodeEventSeverity.Security, NodeEventActor.User, NodeJobReason.NodeDeleted));

            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId}' AND revoked_at IS NULL"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId}' AND is_default"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NodeSession, $"node_id = '{nodeId}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId}' AND status = {(int)NodeJobStatus.Canceled} AND reason = {(int)NodeJobReason.NodeDeleted}"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId_Wider}' AND status = {(int)NodeJobStatus.Queued}"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.NodeRemoved));
        }

        /// <summary>
        /// Verifies that an account has at most one default machine, that the badge moves in the same call that gives it, and that it is only given against an active accepted grant.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task SetNodeDefaultAsync_OneDefaultPerAccount()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid nodeId_A = await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            Guid nodeId_B = await InsertTestNodeAsync(npgsqlConnection, nodeUser);

            Assert.True(await npgsqlConnection.SetNodeDefaultAsync(nodeId_A, nodeUser.UserId, true));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId_A}' AND is_default"));

            Assert.True(await npgsqlConnection.SetNodeDefaultAsync(nodeId_B, nodeUser.UserId, true));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId_A}' AND is_default"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{nodeId_B}' AND is_default"));

            Assert.True(await npgsqlConnection.SetNodeDefaultAsync(nodeId_B, nodeUser.UserId, false));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"user_id = {nodeUser.UserId} AND is_default"));

            Assert.False(await npgsqlConnection.SetNodeDefaultAsync(nodeId_B, nodeUser_Other.UserId, true));
            Assert.False(await npgsqlConnection.SetNodeDefaultAsync(Guid.NewGuid(), nodeUser.UserId, true));
        }

        /// <summary>
        /// Verifies that a consent stores the sharing setting and replaces the approval list each call: only the grants whose accepted time the machine knows exactly are approved again at the machine, and a revoked machine refuses.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task SetNodeConsentAsync_ReplacesTheConsent()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            DiGi.Node.Classes.Node node = TestNode(nodeUser);
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node, "KEY-A"));
            Guid nodeId = node.Id;

            DateTimeOffset acceptedAt = new(2026, 3, 4, 5, 6, 7, 890, TimeSpan.Zero);
            Guid accessId_Owner = Guid.Parse((await ScalarAsync(npgsqlConnection, $"SELECT id FROM {TableName.NodeAccess} WHERE node_id = '{nodeId}' AND user_id = {nodeUser.UserId}"))!);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NodeAccess} SET accepted_at = '2026-03-04 05:06:07.890+00' WHERE id = '{accessId_Owner}';");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.NodeAccess} (id, node_id, user_id, email, role, accepted_at) VALUES (gen_random_uuid(), '{nodeId}', {nodeUser_Other.UserId}, '{nodeUser_Other.Email}', 2, '2026-03-04 05:06:07.890+00');");
            Guid accessId_Member = Guid.Parse((await ScalarAsync(npgsqlConnection, $"SELECT id FROM {TableName.NodeAccess} WHERE node_id = '{nodeId}' AND user_id = {nodeUser_Other.UserId}"))!);

            Assert.True(await npgsqlConnection.SetNodeConsentAsync(nodeId, new NodeConsent(true, null)));
            Assert.Equal("True", await ScalarAsync(npgsqlConnection, $"SELECT accept_shared_jobs FROM {TableName.Node} WHERE id = '{nodeId}'"));

            Assert.True(await npgsqlConnection.SetNodeConsentAsync(nodeId, new NodeConsent(true, [new NodeAccessApproval(accessId_Owner, acceptedAt), new NodeAccessApproval(accessId_Member, acceptedAt.AddHours(1))])));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"id = '{accessId_Owner}' AND approved_at_node IS NOT NULL"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"id = '{accessId_Member}' AND approved_at_node IS NULL"));

            Assert.True(await npgsqlConnection.SetNodeConsentAsync(nodeId, new NodeConsent(false, [new NodeAccessApproval(accessId_Member, acceptedAt)])));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"id = '{accessId_Owner}' AND approved_at_node IS NULL"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"id = '{accessId_Member}' AND approved_at_node IS NOT NULL"));
            Assert.Equal("False", await ScalarAsync(npgsqlConnection, $"SELECT accept_shared_jobs FROM {TableName.Node} WHERE id = '{nodeId}'"));

            Assert.Null(await npgsqlConnection.SetNodeConsentAsync(nodeId, null));
            Assert.False(await npgsqlConnection.SetNodeConsentAsync(Guid.NewGuid(), new NodeConsent(true, null)));
            Assert.True(await npgsqlConnection.RevokeNodeAsync(nodeId, NodeEventType.NodeRemoved, NodeEventSeverity.Security, NodeEventActor.User, NodeJobReason.NodeDeleted));
            Assert.False(await npgsqlConnection.SetNodeConsentAsync(nodeId, new NodeConsent(true, null)));
        }
    }
}
