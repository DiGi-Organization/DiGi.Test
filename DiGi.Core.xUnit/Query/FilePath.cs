using System.IO;
using System.Reflection;

namespace DiGi.Core.xUnit
{
    public static partial class Query
    {
        /// <summary>
        /// Constructs the full file path for a specified file within the "files" directory associated with the provided assembly.
        /// <para>A test repository beside <c>DiGi.Test</c> reads the shared fixtures from there: a file its own "files" directory does not have is taken from <c>DiGi.Test/files</c>.</para>
        /// </summary>
        /// <param name="assembly">The assembly used to determine the base files directory.</param>
        /// <param name="fileName">The name of the file to locate.</param>
        /// <returns>The combined full path to the specified file.</returns>
        public static string? FilePath(this Assembly? assembly, string fileName)
        {
            Assert.NotNull(assembly);
            Assert.False(string.IsNullOrWhiteSpace(fileName));

            string? filesDirectory = FilesDirectory(assembly);
            Assert.False(string.IsNullOrWhiteSpace(filesDirectory));

            string path = Path.Combine(filesDirectory, fileName);
            if (File.Exists(path) || Directory.Exists(path))
            {
                return path;
            }

            string path_Shared = Path.GetFullPath(Path.Combine(filesDirectory, "..", "..", "DiGi.Test", "files", fileName));
            return File.Exists(path_Shared) || Directory.Exists(path_Shared) ? path_Shared : path;
        }
    }
}