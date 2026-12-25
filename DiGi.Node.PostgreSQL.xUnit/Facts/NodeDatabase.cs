using DiGi.Node.PostgreSQL.Constants;
using DiGi.PostgreSQL.Classes;
using DiGi.User.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        private static readonly string[] nodeTableNames =
        [
            TableName.Node,
            TableName.NodeAccess,
            TableName.Pairing,
            TableName.NodeSession,
            TableName.Package,
            TableName.Job,
            TableName.JobClaim,
            TableName.JobLog,
            TableName.Event,
            TableName.NotificationPreference,
            TableName.AiPermission,
            TableName.AiPause,
            TableName.AccessTokenNotice,
            TableName.Setting,
            TableName.ServiceStop,
            TableName.OrphanedAccount,
            TableName.Alarm,
            TableName.Artifact,
            TableName.ArtifactReference,
            TableName.ArtifactUpload,
            TableName.Workflow,
            TableName.RunSetup,
            TableName.WorkflowStep,
        ];

        /// <summary>
        /// Gets the connection of the test <c>node_main</c>, and skips the fact without it.
        /// </summary>
        /// <returns>The connection data.</returns>
        private static ConnectionData RequiredNodeConnectionData()
        {
            ConnectionData? connectionData = TestNodeConnectionData();
            Skip.If(connectionData is null, "Node_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");
            Skip.IfNot(DiGi.PostgreSQL.Query.IsAvailable(connectionData!), "The test node_main is not reachable.");

            return connectionData!;
        }

        /// <summary>
        /// Opens a connection.
        /// </summary>
        /// <param name="connectionData">The connection data.</param>
        /// <returns>The open connection.</returns>
        private static async Task<NpgsqlConnection> OpenAsync(ConnectionData connectionData)
        {
            NpgsqlConnection? result = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData);
            Assert.NotNull(result);
            await result.OpenAsync();

            return result;
        }

        /// <summary>
        /// Opens the test <c>node_main</c> with its tables in place and empty.
        /// </summary>
        /// <returns>The open connection.</returns>
        private static async Task<NpgsqlConnection> OpenEmptyNodeDatabaseAsync()
        {
            NpgsqlConnection result = await OpenAsync(RequiredNodeConnectionData());

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(result));
            await ExecuteAsync(result, $"TRUNCATE {string.Join(", ", nodeTableNames)} CASCADE;");

            return result;
        }

        /// <summary>
        /// Gets the test user database as a user directory, with its <c>users</c> table in place, and skips the fact without it.
        /// </summary>
        /// <returns>The directory.</returns>
        private static async Task<TestUserDirectory> TestUserDirectoryAsync()
        {
            ConnectionData? connectionData = TestUserConnectionData();
            Skip.If(connectionData is null, "User_PostgreSQL_Main.conf is needed in DiGi.Test/user files.");
            Skip.IfNot(DiGi.PostgreSQL.Query.IsAvailable(connectionData!), "The test user database is not reachable.");

            await using (NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData!))
            {
                Assert.True(await UserPostgreSQLConverter.CreateTableAsync(npgsqlConnection));
            }

            return new TestUserDirectory(connectionData!);
        }
    }
}
