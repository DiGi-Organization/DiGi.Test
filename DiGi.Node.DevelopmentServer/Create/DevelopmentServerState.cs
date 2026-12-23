using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace DiGi.Node.DevelopmentServer
{
    public static partial class Create
    {
        /// <summary>
        /// Reads the state of the server, or makes one with new keys at the first start.
        /// </summary>
        /// <param name="directory">The folder of the server.</param>
        /// <returns>The state.</returns>
        public static Classes.DevelopmentServerState DevelopmentServerState(string directory)
        {
            string path = Path.Combine(directory, Constants.FileName.State);
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<Classes.DevelopmentServerState>(File.ReadAllText(path)) ?? throw new InvalidDataException($"{path} cannot be read.");
            }

            return new Classes.DevelopmentServerState() { SessionKey = RandomNumberGenerator.GetHexString(64), OperatorKey = RandomNumberGenerator.GetHexString(64) };
        }
    }
}
