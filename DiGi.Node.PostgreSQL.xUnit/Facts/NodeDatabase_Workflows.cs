using DiGi.Node.Classes;
using DiGi.Node.PostgreSQL.Constants;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Inserts a running workflow that reserved storage.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="nodeUser">The owner.</param>
        /// <param name="requestId">The id of the request, or null for none.</param>
        /// <returns>The id of the workflow.</returns>
        private static async Task<Guid> InsertTestWorkflowAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, Guid? requestId = null)
        {
            Guid result = Guid.NewGuid();
            string requestIdText = requestId is null ? "NULL" : $"'{requestId}'";
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Workflow} (id, owner_user_id, owner_email, request_id, definition_hash, definition, target, status, reserved_bytes, created_by) VALUES ('{result}', {nodeUser.UserId}, '{nodeUser.Email}', {requestIdText}, 'hash', '{{}}', 2, 3, 1024, 1);");

            return result;
        }

        /// <summary>
        /// Inserts the row of a file artifact.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="character">The hexadecimal digit the id is made of.</param>
        /// <returns>The id of the artifact.</returns>
        private static async Task<string> InsertTestArtifactAsync(NpgsqlConnection npgsqlConnection, char character)
        {
            string result = new(character, 64);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Artifact} (sha256, kind, stored_sha256, stored_bytes, content_bytes) VALUES ('{result}', 2, '{result}', 1, 1);");

            return result;
        }

        /// <summary>
        /// Runs a statement and gets the PostgreSQL error it ends with.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="commandText">The statement.</param>
        /// <returns>The SQLSTATE.</returns>
        private static async Task<string> SqlStateAsync(NpgsqlConnection npgsqlConnection, string commandText)
        {
            return (await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(npgsqlConnection, commandText))).SqlState;
        }

        /// <summary>
        /// Verifies that a database made before the workflows gets the tables, the job columns and the indexes, and that its jobs stay.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_DatabaseBeforeWorkflows_IsUpgraded()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection));
            await ExecuteAsync(npgsqlConnection,
                $"DROP TABLE {TableName.WorkflowStep}, {TableName.Workflow}, {TableName.ArtifactUpload}, {TableName.ArtifactReference}, {TableName.Artifact}; " +
                $"ALTER TABLE {TableName.Job} DROP COLUMN step_id, DROP COLUMN memo_key, DROP COLUMN input_artifacts, DROP COLUMN output_artifacts, DROP COLUMN outputs, DROP COLUMN element_index, DROP COLUMN element_count, DROP COLUMN reused_at; " +
                $"DROP INDEX IF EXISTS node.{IndexName.JobWorkflow};");

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));

            foreach (string tableName in nodeTableNames)
            {
                Assert.Equal(tableName, await ScalarAsync(npgsqlConnection, $"SELECT to_regclass('{tableName}')::text"));
            }

            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM pg_indexes WHERE schemaname = 'node' AND indexname IN ('{IndexName.JobWorkflow}', '{IndexName.JobMemo}')"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId}' AND step_id IS NULL AND memo_key IS NULL AND input_artifacts IS NULL AND output_artifacts IS NULL AND outputs IS NULL AND element_index IS NULL AND element_count = 1 AND reused_at IS NULL"));
        }

        /// <summary>
        /// Verifies that one missing job column is enough to bring the schema up to date, although every table and index exists.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_MissingJobColumn_IsAdded()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {TableName.Job} DROP COLUMN output_artifacts;");

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'node' AND table_name = 'job' AND column_name = 'output_artifacts'"));
        }

        /// <summary>
        /// Verifies that the workflows of the version before the engine get the column of their input artifacts.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_MissingWorkflowColumn_IsAdded()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await InsertTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"));
            await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {TableName.Workflow} DROP COLUMN input_artifacts, DROP COLUMN stuck_since;");

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Workflow, "input_artifacts IS NULL AND stuck_since IS NULL"));
        }

        /// <summary>
        /// Verifies that a request id is used once for an account, and that another account and workflows without one are free of it.
        /// </summary>
        [MediumSkippableFact]
        public async Task Workflow_RequestId_IsUniquePerOwner()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            Guid requestId = Guid.NewGuid();
            await InsertTestWorkflowAsync(npgsqlConnection, nodeUser, requestId);
            await InsertTestWorkflowAsync(npgsqlConnection, nodeUser);
            await InsertTestWorkflowAsync(npgsqlConnection, nodeUser);
            await InsertTestWorkflowAsync(npgsqlConnection, new NodeUser(2, "d@e.f"), requestId);

            PostgresException postgresException = await Assert.ThrowsAsync<PostgresException>(() => InsertTestWorkflowAsync(npgsqlConnection, nodeUser, requestId));

            Assert.Equal(PostgresErrorCodes.UniqueViolation, postgresException.SqlState);
            Assert.Equal(IndexName.WorkflowRequest, postgresException.ConstraintName);
        }

        /// <summary>
        /// Verifies that an artifact with a reference cannot be deleted, that a reference needs its artifact, and that an account has one reference for each artifact.
        /// </summary>
        [MediumSkippableFact]
        public async Task Artifact_Reference_KeepsArtifact()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            string sha256 = await InsertTestArtifactAsync(npgsqlConnection, 'a');
            string commandText = $"INSERT INTO {TableName.ArtifactReference} (owner_user_id, sha256, role) VALUES (1, '{sha256}', 1);";
            await ExecuteAsync(npgsqlConnection, commandText);

            Assert.Equal(PostgresErrorCodes.UniqueViolation, await SqlStateAsync(npgsqlConnection, commandText));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await SqlStateAsync(npgsqlConnection, $"DELETE FROM {TableName.Artifact};"));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await SqlStateAsync(npgsqlConnection, commandText.Replace(sha256, new string('b', 64))));

            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.ArtifactReference}; DELETE FROM {TableName.Artifact};");
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Artifact));
        }

        /// <summary>
        /// Verifies that the tables take only an id that is safe as a file name: 64 lower-case hexadecimal digits.
        /// </summary>
        [MediumSkippableFact]
        public async Task Artifact_Id_IsHexadecimal()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            foreach (string sha256 in new string[] { "", "../x", new('A', 64), new('a', 63), new('a', 65), new string('a', 64) + "\n" })
            {
                Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateAsync(npgsqlConnection, $"INSERT INTO {TableName.Artifact} (sha256, kind, stored_sha256, stored_bytes, content_bytes) VALUES ('{sha256}', 2, 'x', 1, 1);"));
                Assert.Equal(PostgresErrorCodes.CheckViolation, await SqlStateAsync(npgsqlConnection, $"INSERT INTO {TableName.ArtifactUpload} (id, user_id, kind, sha256) VALUES ('{Guid.NewGuid()}', 1, 2, '{sha256}');"));
            }
        }

        /// <summary>
        /// Verifies that the steps of a workflow go with it.
        /// </summary>
        [MediumSkippableFact]
        public async Task Workflow_Deleted_TakesItsSteps()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid workflowId = await InsertTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"));
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.WorkflowStep} (workflow_id, step_id, status) VALUES ('{workflowId}', 'solve', 1);");

            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Workflow};");

            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.WorkflowStep));
        }
    }
}
