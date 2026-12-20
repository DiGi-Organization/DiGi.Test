using System;
using System.IO;
using System.Reflection;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Reads the HOST, PORT and DATABASE keys of a connection file, the way the scripts read a conf.
        /// </summary>
        /// <param name="path">Path of the connection file.</param>
        /// <param name="host">The HOST key, or null when the file is missing or names none.</param>
        /// <param name="port">The PORT key, or 5432 when the file names none.</param>
        /// <param name="database">The DATABASE key, or null when the file is missing or names none.</param>
        /// <returns>True when both a host and a database were read; otherwise, false.</returns>
        private static bool TryReadEndpoint(string path, out string? host, out int port, out string? database)
        {
            host = null;
            port = 5432;
            database = null;

            if (!File.Exists(path))
            {
                return false;
            }

            foreach (string line in File.ReadAllLines(path))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                int separator = trimmed.IndexOf('=');
                if (separator < 1)
                {
                    continue;
                }

                string key = trimmed.Substring(0, separator).Trim().ToUpperInvariant();
                string value = trimmed.Substring(separator + 1).Trim().Trim('"');

                if (key == "HOST")
                {
                    host = value;
                }
                else if (key == "PORT" && int.TryParse(value, out int port_Value))
                {
                    port = port_Value;
                }
                else if (key == "DATABASE")
                {
                    database = value;
                }
            }

            return !string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(database);
        }

        /// <summary>
        /// Verifies that <c>Node_PostgreSQL_Test.conf</c> does not name the database that <c>Node_PostgreSQL_Main.conf</c> names - a test conf pointing at the host's <c>node_main</c> would run every database fact on the database the deployed service reads, so this plain fact fails on it instead of skipping (a skip alone reads green, <c>Coding - PostgreSQL.md</c> section 6).
        /// <para>Returns without asserting when either file is missing: without the test conf every database fact skips, and the host conf exists only where the production node_main was set up.</para>
        /// </summary>
        [Fact]
        public void NodeMain_TestConf_IsNotHostDatabase()
        {
            string? directory_UserFiles = Core.xUnit.Query.UserFilesDirectory(Assembly.GetExecutingAssembly());
            Assert.False(string.IsNullOrWhiteSpace(directory_UserFiles), "The DiGi.Test/user files directory could not be resolved.");

            string path_Test = Path.Combine(directory_UserFiles!, "Node_PostgreSQL_Test.conf");
            if (!File.Exists(path_Test))
            {
                return;
            }

            DirectoryInfo? directoryInfo_Workspace = Directory.GetParent(directory_UserFiles!)?.Parent;
            Assert.NotNull(directoryInfo_Workspace);

            string path_Host = Path.Combine(directoryInfo_Workspace!.FullName, "DiGi.Node", "user files", "Node_PostgreSQL_Main.conf");
            if (!File.Exists(path_Host))
            {
                return;
            }

            Assert.True(TryReadEndpoint(path_Test, out string? host_Test, out int port_Test, out string? database_Test), $"{path_Test} names no host and database.");
            Assert.True(TryReadEndpoint(path_Host, out string? host_Host, out int port_Host, out string? database_Host), $"{path_Host} names no host and database.");

            bool sameDatabase = string.Equals(host_Test?.Trim(), host_Host?.Trim(), StringComparison.OrdinalIgnoreCase)
                && port_Test == port_Host
                && string.Equals(database_Test?.Trim(), database_Host?.Trim(), StringComparison.OrdinalIgnoreCase);

            Assert.False(sameDatabase, $"Node_PostgreSQL_Test.conf names {host_Test}:{port_Test}/{database_Test}, the database of Node_PostgreSQL_Main.conf. The facts would run on the host's node_main (DiGi-Organization/DiGi.Maintenance#23, Coding - PostgreSQL.md section 6).");
        }
    }
}
