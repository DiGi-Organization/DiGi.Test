using System.IO;
using System.Security.Cryptography;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets the SHA-256 of a file.
        /// </summary>
        /// <param name="path">The path of the file.</param>
        /// <returns>The hash, as lower-case hexadecimal digits.</returns>
        public static string FileHash(string path)
        {
            using FileStream fileStream = File.OpenRead(path);
            return System.Convert.ToHexStringLower(SHA256.HashData(fileStream));
        }
    }
}
