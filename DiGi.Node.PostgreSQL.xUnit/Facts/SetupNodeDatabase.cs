using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Returns the path of the one-time setup script <c>DiGi.Maintenance/Scripts/SetupNodeDatabase.ps1</c> of this workspace.
        /// <para>The script lives in a sibling repository, so it is reached from <c>DiGi.Test/files</c> the way the other facts reach a committed file outside their own project.</para>
        /// </summary>
        /// <returns>The path of the script.</returns>
        private static string SetupNodeDatabaseScript()
        {
            string? directory_Files = Core.xUnit.Query.FilesDirectory(Assembly.GetExecutingAssembly());
            Assert.False(string.IsNullOrWhiteSpace(directory_Files), "The DiGi.Test/files directory could not be resolved.");

            DirectoryInfo? directoryInfo_Workspace = Directory.GetParent(directory_Files!)?.Parent;
            Assert.NotNull(directoryInfo_Workspace);

            string path = Path.Combine(directoryInfo_Workspace!.FullName, "DiGi.Maintenance", "Scripts", "SetupNodeDatabase.ps1");
            Assert.True(File.Exists(path), $"The one-time setup script of DiGi-Organization/DiGi.Maintenance#23 was not found at '{path}'.");
            return path;
        }

        /// <summary>
        /// Verifies that the setup script of DiGi-Organization/DiGi.Maintenance#23 exists where the issue puts it: a PowerShell script with comment-based help, a parameter block, the stop-on-error preference, an ASCII body without a byte-order mark, and the sentence that it is never run against production without the owner.
        /// </summary>
        [Fact]
        public void SetupNodeDatabase_ScriptExists()
        {
            string path = SetupNodeDatabaseScript();

            byte[] bytes = File.ReadAllBytes(path);
            Assert.DoesNotContain(bytes, byte_Value => byte_Value > 127);

            string text = File.ReadAllText(path);
            Assert.StartsWith("<#", text, StringComparison.Ordinal);
            Assert.Contains(".SYNOPSIS", text, StringComparison.Ordinal);
            Assert.Contains("param(", text, StringComparison.Ordinal);
            Assert.Contains("$ErrorActionPreference = 'Stop'", text, StringComparison.Ordinal);
            Assert.Contains("never run against production without the owner", text, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that the setup script creates no table, grants nothing, never uses a cmdlet that writes a file, and writes only into the temporary folder - the static half of the acceptance criteria "creates no tables, no grants and writes no password to a file in git".
        /// <para>SQL keywords in the script are uppercase, so the case-sensitive matches cannot be satisfied away by the help text.</para>
        /// </summary>
        [Fact]
        public void SetupNodeDatabase_ScriptCreatesNoTablesNoGrants()
        {
            string text = File.ReadAllText(SetupNodeDatabaseScript());

            Assert.DoesNotContain("CREATE TABLE", text, StringComparison.Ordinal);
            Assert.DoesNotContain("GRANT ", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Out-File", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Set-Content", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Add-Content", text, StringComparison.Ordinal);

            foreach (Match match in Regex.Matches(text, "WriteAllText\\((\\$\\w+)"))
            {
                string variable = Regex.Escape(match.Groups[1].Value);
                Assert.Matches(variable + "\\s*=\\s*Join-Path \\(\\[System\\.IO\\.Path\\]::GetTempPath\\(\\)\\)", text);
            }
        }

        /// <summary>
        /// Verifies that no line of the setup script carrying a secret (the conf password, the psql password environment variable or the environment variable the role password enters through) writes it to the screen or to a file, that both environment variables are cleared, and that no password literal appears in the script.
        /// </summary>
        [Fact]
        public void SetupNodeDatabase_ScriptNeverEmitsPassword()
        {
            string path = SetupNodeDatabaseScript();

            string[] lines = File.ReadAllLines(path);
            string text = string.Join("\n", lines);

            string[] secrets = ["env:PGPASSWORD", "env:DIGI_NODE_PASSWORD", "$settings['PASSWORD']", "$secret"];
            string[] outputs = ["Write-Host", "Write-Output", "Write-Error", "Write-Warning", "Write-Verbose", "Write-Debug", "Out-File", "Set-Content", "Add-Content", "Tee-Object", "ConvertTo-Json", "Export-Csv"];
            Regex redirect = new("\\s>>?\\s*\\S");

            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index];

                bool carriesSecret = false;
                foreach (string secret in secrets)
                {
                    if (line.Contains(secret, StringComparison.OrdinalIgnoreCase))
                    {
                        carriesSecret = true;
                        break;
                    }
                }

                if (!carriesSecret)
                {
                    continue;
                }

                bool writes = redirect.IsMatch(line);
                if (!writes)
                {
                    foreach (string output in outputs)
                    {
                        if (line.Contains(output, StringComparison.OrdinalIgnoreCase))
                        {
                            writes = true;
                            break;
                        }
                    }
                }

                Assert.False(writes, $"Line {index + 1} carries a secret and writes it out: {line.Trim()}");
            }

            Assert.Contains("Remove-Item Env:PGPASSWORD", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Remove-Item Env:DIGI_NODE_PASSWORD", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(new Regex("password\\s+'", RegexOptions.IgnoreCase), text);
        }
    }
}
