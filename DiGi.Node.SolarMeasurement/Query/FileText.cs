using System.IO;
using System.IO.Compression;
using System.Text;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Reads the text of a file, compressed when its name ends with <c>.gz</c>.
        /// </summary>
        /// <param name="path">The path of the file.</param>
        /// <returns>The text.</returns>
        public static string FileText(string path)
        {
            using FileStream fileStream = File.OpenRead(path);
            using Stream stream = path.EndsWith(".gz", System.StringComparison.OrdinalIgnoreCase) ? new GZipStream(fileStream, CompressionMode.Decompress) : fileStream;
            using StreamReader streamReader = new(stream, Encoding.UTF8);
            return streamReader.ReadToEnd();
        }
    }
}
