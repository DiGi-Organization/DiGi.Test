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
        private static NodeRunSetup TestRunSetup(string name, string? packageName, string? workflowName = null, PackageTrust packageTrust = PackageTrust.System, Guid? id = null)
        {
            return new NodeRunSetup(id ?? Guid.NewGuid(), name, packageName, workflowName, packageTrust, "1.0.0", """{"a":1}""", NodeJobTarget.OwnNodes, null, false, null, null, default, default);
        }

        /// <summary>
        /// Verifies the rules of <c>node.run_setup</c>: exactly one script or workflow, one name for each account, and no more setups than the limit (25 §6).
        /// </summary>
        [MediumSkippableFact]
        public async Task RunSetup_SourceNameAndLimit()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            foreach ((string? packageName, string? workflowName) in new (string?, string?)[] { ("script", "workflow"), (null, null) })
            {
                PostgresException postgresException = await Assert.ThrowsAsync<PostgresException>(() => npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("both or neither", packageName, workflowName), 1, 50));
                Assert.Equal(PostgresErrorCodes.CheckViolation, postgresException.SqlState);
            }

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("one", "script"), 1, 2));
            Assert.Equal(NodeInsertOutcome.Conflict, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("one", null, "workflow"), 1, 2));
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("one", "script"), 2, 2));

            Guid id = Guid.NewGuid();
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("two", null, "workflow", id: id), 1, 2));
            Assert.Equal(NodeInsertOutcome.LimitReached, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("three", "script"), 1, 2));

            // A rename to a used name and a change of another account's setup.
            Assert.Equal(NodeInsertOutcome.Conflict, await npgsqlConnection.UpdateNodeRunSetupAsync(TestRunSetup("one", null, "workflow", id: id), 1));
            Assert.Equal(NodeInsertOutcome.NotFound, await npgsqlConnection.UpdateNodeRunSetupAsync(TestRunSetup("mine", null, "workflow", id: id), 2));
            Assert.Equal(false, await npgsqlConnection.DeleteNodeRunSetupAsync(id, 2));
            Assert.Empty((await npgsqlConnection.NodeRunSetupResultsAsync(2, id))!);

            Guid jobId = Guid.NewGuid();
            Assert.Equal(true, await npgsqlConnection.SetNodeRunSetupRunAsync(id, 1, jobId, null, "2.0.0", true));
            NodeRunSetup nodeRunSetup = Assert.Single((await npgsqlConnection.NodeRunSetupResultsAsync(1, id))!).NodeRunSetup!;
            Assert.Equal(("two", "2.0.0", true, jobId), (nodeRunSetup.Name, nodeRunSetup.Version, nodeRunSetup.SharedDataWriter, nodeRunSetup.LastJobId!.Value));

            Assert.Equal(true, await npgsqlConnection.DeleteNodeRunSetupAsync(id, 1));
            Assert.Single((await npgsqlConnection.NodeRunSetupResultsAsync(1))!);
        }

        /// <summary>
        /// Verifies that the sweep removes the setups of a script of the account that has no version left, and keeps the others (25 §6).
        /// </summary>
        [MediumSkippableFact]
        public async Task RunSetup_GoesWithTheDeletedScript()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("Own.Script", PackageTrust.User), nodeUser);

            foreach (NodeRunSetup nodeRunSetup in new[] { TestRunSetup("own", "Own.Script", null, PackageTrust.User), TestRunSetup("system", "Own.Script"), TestRunSetup("workflow", null, "study") })
            {
                Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeRunSetupAsync(nodeRunSetup, nodeUser.UserId, 50));
            }

            Assert.NotNull(await npgsqlConnection.DeleteExpiredNodeDataAsync());
            Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.RunSetup));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET disabled_at = now() WHERE id = '{packageId}';");
            Assert.NotNull(await npgsqlConnection.DeleteExpiredNodeDataAsync());

            Assert.Equal("system,workflow", await ScalarAsync(npgsqlConnection, $"SELECT string_agg(name, ',' ORDER BY name) FROM {TableName.RunSetup}"));
        }
    }
}
