using System.IO;
using System.IO.Compression;
using System.Text;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Writes a text file, compressed when its name ends with <c>.gz</c>. It gets its name only once it is whole, so a run that was stopped leaves no half file behind.
        /// </summary>
        /// <param name="text">The text.</param>
        /// <param name="path">The path of the file; its folder is made when it is missing.</param>
        public static void WriteText(this string text, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string path_Temp = path + ".tmp";
            using (FileStream fileStream = File.Create(path_Temp))
            {
                using Stream stream = path.EndsWith(".gz", System.StringComparison.OrdinalIgnoreCase) ? new GZipStream(fileStream, CompressionLevel.Optimal) : fileStream;
                stream.Write(new UTF8Encoding(false).GetBytes(text));
            }

            File.Move(path_Temp, path, true);
        }
    }
}
