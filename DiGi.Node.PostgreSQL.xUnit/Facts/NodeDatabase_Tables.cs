using DiGi.Node.PostgreSQL.Constants;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies on the test <c>node_main</c> that two first runs at once both succeed on an empty schema, that a further run changes nothing, and that every table of the design exists afterwards.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_TwoFirstRunsAtOnce_BothSucceed()
        {
            ConnectionData connectionData = RequiredNodeConnectionData();

            await using NpgsqlConnection npgsqlConnection = await OpenAsync(connectionData);
            await ExecuteAsync(npgsqlConnection, $"DROP TABLE IF EXISTS {string.Join(", ", nodeTableNames)} CASCADE;");

            await using NpgsqlConnection npgsqlConnection_1 = await OpenAsync(connectionData);
            await using NpgsqlConnection npgsqlConnection_2 = await OpenAsync(connectionData);

            bool[] results = await Task.WhenAll(
                Task.Run(() => DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection_1)),
                Task.Run(() => DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection_2)));

            Assert.Equal([true, true], results);
            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));
            foreach (string tableName in nodeTableNames)
            {
                Assert.Equal(tableName, await ScalarAsync(npgsqlConnection, $"SELECT to_regclass('{tableName}')::text"));
            }
        }

        /// <summary>
        /// Verifies on the test <c>node_main</c> that a run over a complete schema waits for nobody: it returns while another transaction holds the write lock of a table, which <c>CREATE INDEX IF NOT EXISTS</c> would wait for.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_CompleteSchema_TakesNoTableLock()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using NpgsqlConnection npgsqlConnection_Writer = await OpenAsync(RequiredNodeConnectionData());
            await using NpgsqlTransaction npgsqlTransaction = await npgsqlConnection_Writer.BeginTransactionAsync();
            await ExecuteAsync(npgsqlConnection_Writer, $"UPDATE {TableName.Job} SET reason = reason WHERE false;");

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection, 5));
        }

        /// <summary>
        /// Verifies on the test <c>node_main</c> that a database made before the indexes of the events of a machine and of the open decisions gets them with the next start, and that the heartbeat finds the newest event of its machine through the first.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_OlderDatabase_GetsTheEventIndexes()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await ExecuteAsync(npgsqlConnection, "DROP INDEX IF EXISTS node.idx_event_node_id_created_at, node.idx_event_open_decision;");

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));
            Assert.Equal("2", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM pg_indexes WHERE schemaname = 'node' AND indexname IN ('idx_event_node_id_created_at', 'idx_event_open_decision')"));

            // An empty table is always read whole, so the plan is asked for with that way made expensive.
            await ExecuteAsync(npgsqlConnection, "SET enable_seqscan = off;");
            await using NpgsqlCommand npgsqlCommand = new($"EXPLAIN SELECT max(created_at) FROM {TableName.Event} WHERE node_id = '{Guid.NewGuid()}';", npgsqlConnection);
            List<string> lines = [];
            await using NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync();
            while (await npgsqlDataReader.ReadAsync())
            {
                lines.Add(npgsqlDataReader.GetString(0));
            }

            Assert.Contains(lines, x => x.Contains("idx_event_node_id_created_at", StringComparison.Ordinal));
        }

        /// <summary>
        /// Verifies on the test <c>node_main</c> that every account column of the schema is an <c>integer</c>: accounts are keyed by id, never by email.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_AccountColumns_AreIntegers()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            Assert.Equal("17", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'node' AND column_name LIKE '%user_id'"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'node' AND column_name LIKE '%user_id' AND data_type <> 'integer'"));
        }
    }
}
