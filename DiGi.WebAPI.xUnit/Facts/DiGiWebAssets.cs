using System.IO;
using System.Reflection;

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
