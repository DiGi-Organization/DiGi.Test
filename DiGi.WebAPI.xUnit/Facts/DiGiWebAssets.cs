using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the shared web assets owned by DiGi.WebAPI exist under its wwwroot: css/digi-web.css, js/json-tree.js and js/http-refusal.js.
        /// <para>The consumers copy this folder at build time (CopyDiGiWebAssets target); a missing file would leave a host page without its styles or a module import unresolved, with a clean build.</para>
        /// </summary>
        [Fact]
        public void DiGiWebAssets_Exist()
        {
            string wwwrootDirectory = Path.Combine(WorkspaceDirectory(), "DiGi.WebAPI", "DiGi.WebAPI", "wwwroot");

            Assert.True(File.Exists(Path.Combine(wwwrootDirectory, "css", "digi-web.css")));
            Assert.True(File.Exists(Path.Combine(wwwrootDirectory, "js", "json-tree.js")));
            Assert.True(File.Exists(Path.Combine(wwwrootDirectory, "js", "http-refusal.js")));
        }

        /// <summary>
        /// Tests that json-tree.js and http-refusal.js owned by DiGi.WebAPI are, below their owner header, hash-equal to the copies DiGi.GIS.WebAPI.UI still keeps (CR stripped).
        /// <para>TODO [DiGiWebAssetsMove]: a guard while two copies exist - remove this fact when DiGi.GIS.WebAPI.UI#99 switches that project to the CopyDiGiWebAssets target (its wwwroot/js copies are then build output, no longer edited there). The owner header is everything up to the first blank line of the DiGi.WebAPI file; the text below it is the moved original.</para>
        /// </summary>
        [Fact]
        public void DiGiWebAssets_GISCopiesIdentical()
        {
            string workspaceDirectory = WorkspaceDirectory();

            foreach (string fileName in new string[] { "json-tree.js", "http-refusal.js" })
            {
                string text_WebAPI = File.ReadAllText(Path.Combine(workspaceDirectory, "DiGi.WebAPI", "DiGi.WebAPI", "wwwroot", "js", fileName)).Replace("\r", string.Empty, StringComparison.Ordinal);
                string text_GIS = File.ReadAllText(Path.Combine(workspaceDirectory, "DiGi.GIS.WebAPI.UI", "DiGi.GIS.WebAPI.UI", "wwwroot", "js", fileName)).Replace("\r", string.Empty, StringComparison.Ordinal);

                Assert.StartsWith("// Owner: DiGi.WebAPI", text_WebAPI, StringComparison.Ordinal);

                int index = text_WebAPI.IndexOf("\n\n", StringComparison.Ordinal);
                Assert.True(index > 0, fileName);

                string text_WebAPI_Body = text_WebAPI[(index + 2)..];

                Assert.Equal(Hash(text_GIS), Hash(text_WebAPI_Body));
            }

            static string Hash(string text)
            {
                return System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            }
        }

        /// <summary>
        /// Returns the workspace root - the parent of DiGi.Test - resolved from the shared fixture folder DiGi.Test/files.
        /// </summary>
        /// <returns>The absolute path of the workspace root.</returns>
        private static string WorkspaceDirectory()
        {
            string? filesDirectory = Core.xUnit.Query.FilesDirectory(Assembly.GetExecutingAssembly());
            Assert.False(string.IsNullOrWhiteSpace(filesDirectory));

            string? workspaceDirectory = Path.GetDirectoryName(Path.GetDirectoryName(filesDirectory));
            Assert.False(string.IsNullOrWhiteSpace(workspaceDirectory));

            return workspaceDirectory!;
        }
    }
}
