using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a session resolves only while it is live and its machine is not revoked: an expired session, a revoked machine and an unknown token all resolve to nothing.
        /// <para>Medium test (a live test database): runs when DIGI_TEST_MAX_DURATION is Medium (the default) or Long.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSession_ResolvesOnlyLiveSessions()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            DiGi.Node.Classes.Node node = TestNode(nodeUser);
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node, "KEY-A"));
            Guid nodeId = node.Id;

            Assert.True(await npgsqlConnection.InsertNodeSessionAsync("hash-live", nodeId, DiGi.Node.Query.KeyPublicHash("KEY-A"), DateTimeOffset.UtcNow.AddMinutes(10)));
            NodeSessionLookupResult? nodeSessionLookupResult = await npgsqlConnection.NodeSessionAsync("hash-live");
            Assert.NotNull(nodeSessionLookupResult);
            Assert.Equal(nodeId, nodeSessionLookupResult.Node.Id);
            Assert.Equal(DiGi.Node.Query.KeyPublicHash("KEY-A"), nodeSessionLookupResult.KeyPublicHash);

            Assert.True(await npgsqlConnection.InsertNodeSessionAsync("hash-expired", nodeId, DiGi.Node.Query.KeyPublicHash("KEY-A"), DateTimeOffset.UtcNow.AddMinutes(-1)));
            Assert.Null(await npgsqlConnection.NodeSessionAsync("hash-expired"));

            DiGi.Node.Classes.Node node_Other = TestNode(nodeUser);
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node_Other, "KEY-B"));
            Assert.True(await npgsqlConnection.InsertNodeSessionAsync("hash-revoked", node_Other.Id, DiGi.Node.Query.KeyPublicHash("KEY-B"), DateTimeOffset.UtcNow.AddMinutes(10)));
            Assert.True(await npgsqlConnection.RevokeNodeAsync(node_Other.Id, NodeEventType.NodeRemoved, NodeEventSeverity.Security, NodeEventActor.User, NodeJobReason.NodeDeleted));
            Assert.Null(await npgsqlConnection.NodeSessionAsync("hash-revoked"));

            Assert.Null(await npgsqlConnection.NodeSessionAsync("hash-unknown"));
        }
    }
}
