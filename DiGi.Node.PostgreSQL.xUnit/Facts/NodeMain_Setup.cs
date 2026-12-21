using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Reads the node test connection file of the facts, <c>Node_PostgreSQL_Test.conf</c> in the git-ignored <c>DiGi.Test/user files/</c>.
        /// </summary>
        /// <returns>The connection data, or null when the file is missing or incomplete.</returns>
        private static ConnectionData? TestNodeConnectionData()
        {
            string? directory_UserFiles = Core.xUnit.Query.UserFilesDirectory(Assembly.GetExecutingAssembly());
            if (string.IsNullOrWhiteSpace(directory_UserFiles))
            {
                return null;
            }

            string path = Path.Combine(directory_UserFiles, "Node_PostgreSQL_Test.conf");
            if (!File.Exists(path))
            {
                return null;
            }

            // The facts delete rows, so a test conf that names the host's database is refused here as well as by its own fact.
            string? directory_Workspace = Directory.GetParent(directory_UserFiles)?.Parent?.FullName;
            Assert.False(string.IsNullOrWhiteSpace(directory_Workspace), "The workspace folder could not be resolved.");

            string path_Host = Path.Combine(directory_Workspace!, "DiGi.Node", "user files", "Node_PostgreSQL_Main.conf");
            if (TryReadEndpoint(path_Host, out string? host_Host, out int port_Host, out string? database_Host) && TryReadEndpoint(path, out string? host, out int port, out string? database))
            {
                Assert.False(string.Equals(host, host_Host, StringComparison.OrdinalIgnoreCase) && port == port_Host && string.Equals(database, database_Host, StringComparison.OrdinalIgnoreCase), "Node_PostgreSQL_Test.conf names the database of Node_PostgreSQL_Main.conf; no fact runs on it.");
            }

            return DiGi.PostgreSQL.Create.ConnectionData(DiGi.PostgreSQL.Create.PostgreSQLConfigurationFile(path));
        }

        /// <summary>
        /// Reads the user test connection file, <c>User_PostgreSQL_Main.conf</c> in the git-ignored <c>DiGi.Test/user files/</c>; a <c>.conf</c> never names production (<c>Coding - PostgreSQL.md</c> section 6).
        /// </summary>
        /// <returns>The connection data, or null when the file is missing or incomplete.</returns>
        private static ConnectionData? TestUserConnectionData()
        {
            string? directory_UserFiles = Core.xUnit.Query.UserFilesDirectory(Assembly.GetExecutingAssembly());
            if (string.IsNullOrWhiteSpace(directory_UserFiles))
            {
                return null;
            }

            string path = Path.Combine(directory_UserFiles, "User_PostgreSQL_Main.conf");
            if (!File.Exists(path))
            {
                return null;
            }

            return DiGi.PostgreSQL.Create.ConnectionData(DiGi.PostgreSQL.Create.PostgreSQLConfigurationFile(path));
        }

        /// <summary>
        /// Runs a single-value query and returns it as text, or null when it answered null.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="commandText">The query.</param>
        /// <returns>The value as text, or null.</returns>
        private static async Task<string?> ScalarAsync(NpgsqlConnection npgsqlConnection, string commandText)
        {
            await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
            object? result = await npgsqlCommand.ExecuteScalarAsync();
            return result is null ? null : System.Convert.ToString(result, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Runs a statement that answers nothing.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="commandText">The statement.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private static async Task ExecuteAsync(NpgsqlConnection npgsqlConnection, string commandText)
        {
            await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
            await npgsqlCommand.ExecuteNonQueryAsync();
        }

        /// <summary>
        /// Verifies on the test <c>node_main</c> that a connection as <c>digi_node</c> is accepted, that <c>digi_node</c> owns the schema <c>node</c> and may create in it, and that this fact itself can create a scratch table there and drops it again - the setup script creates none (DiGi-Organization/DiGi.Maintenance#23).
        /// <para>Skips without <c>Node_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c> or when the test database is not reachable.</para>
        /// <para>Medium test (a live database server; under 0.5 s measured alone): it creates the scratch table <c>zz_node_setup_check</c> and drops it before and after.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeMain_ConnectsAsDigiNode_OwnsSchema_CanCreateTable()
        {
            ConnectionData? connectionData = TestNodeConnectionData();
            Skip.If(connectionData is null, "Node_PostgreSQL_Test.conf is needed in DiGi.Test/user files - point it at the test node_main the setup script created.");
            Assert.Equal("digi_node", connectionData!.Username);
            Skip.IfNot(DiGi.PostgreSQL.Query.IsAvailable(connectionData), "The test node_main is not reachable.");

            await using (NpgsqlConnection? npgsqlConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData))
            {
                Assert.NotNull(npgsqlConnection);
                await npgsqlConnection.OpenAsync();

                Assert.Equal("digi_node", await ScalarAsync(npgsqlConnection, "SELECT current_user"));
                Assert.Equal(connectionData.Database, await ScalarAsync(npgsqlConnection, "SELECT current_database()"));

                Assert.Equal("digi_node", await ScalarAsync(npgsqlConnection, "SELECT schema_owner FROM information_schema.schemata WHERE catalog_name = current_database() AND schema_name = 'node'"));
                Assert.Equal("allowed", await ScalarAsync(npgsqlConnection, "SELECT CASE WHEN has_schema_privilege('node'::text, 'USAGE') AND has_schema_privilege('node'::text, 'CREATE') THEN 'allowed' ELSE 'refused' END"));

                try
                {
                    await ExecuteAsync(npgsqlConnection, "DROP TABLE IF EXISTS \"node\".zz_node_setup_check;");
                    await ExecuteAsync(npgsqlConnection, "CREATE TABLE \"node\".zz_node_setup_check (id int);");
                    Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*)::text FROM information_schema.tables WHERE table_schema = 'node' AND table_name = 'zz_node_setup_check'"));
                }
                finally
                {
                    await ExecuteAsync(npgsqlConnection, "DROP TABLE IF EXISTS \"node\".zz_node_setup_check;");
                }
            }
        }

        /// <summary>
        /// Verifies the role boundary of DiGi-Organization/DiGi.Maintenance#23: connected to the user database as <c>digi_node</c>, a read of the <c>users</c> table is refused with <c>42501</c> - the role split that keeps node code away from password hashes and access tokens.
        /// <para>The precondition is created by this fact itself: the <c>users</c> table is made with <c>DiGi.User.PostgreSQL</c>'s own <c>CreateTableAsync</c> on the test user database, never copied from production (issue scope 7).</para>
        /// <para>Skips without either connection file in <c>DiGi.Test/user files</c> or when the test user database is not reachable.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeMain_DigiNode_CannotReadUsers()
        {
            ConnectionData? connectionData_Node = TestNodeConnectionData();
            Skip.If(connectionData_Node is null, "Node_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            ConnectionData? connectionData_User = TestUserConnectionData();
            Skip.If(connectionData_User is null, "User_PostgreSQL_Main.conf is needed in DiGi.Test/user files.");
            Skip.IfNot(DiGi.PostgreSQL.Query.IsAvailable(connectionData_User!), "The test user database is not reachable.");

            Assert.False(string.IsNullOrWhiteSpace(connectionData_User!.Host));
            Assert.False(string.IsNullOrWhiteSpace(connectionData_User.Database));
            Assert.False(string.IsNullOrWhiteSpace(connectionData_Node!.Username));

            await using (NpgsqlConnection? userConnection = DiGi.PostgreSQL.Create.NpgsqlConnection(connectionData_User))
            {
                Assert.NotNull(userConnection);
                await userConnection.OpenAsync();
                Assert.True(await DiGi.User.PostgreSQL.Classes.UserPostgreSQLConverter.CreateTableAsync(userConnection));
            }

            NpgsqlConnectionStringBuilder npgsqlConnectionStringBuilder = new()
            {
                Host = connectionData_User.Host,
                Port = connectionData_User.Port ?? 5432,
                Database = connectionData_User.Database,
                Username = connectionData_Node.Username,
                Password = connectionData_Node.Password
            };

            await using NpgsqlConnection npgsqlConnection = new(npgsqlConnectionStringBuilder.ConnectionString);

            try
            {
                await npgsqlConnection.OpenAsync();
            }
            catch (NpgsqlException npgsqlException)
            {
                // Refused even to connect is the same boundary: digi_node has no right in the user database at all.
                Assert.Equal("42501", npgsqlException.SqlState);
                return;
            }

            NpgsqlException readException = await Assert.ThrowsAnyAsync<NpgsqlException>(async () =>
            {
                await using NpgsqlCommand npgsqlCommand = new("SELECT id FROM users LIMIT 1", npgsqlConnection);
                await npgsqlCommand.ExecuteScalarAsync();
            });

            Assert.Equal("42501", readException.SqlState);
        }
    }
}
