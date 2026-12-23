using DiGi.Node.DevelopmentServer.Classes;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace DiGi.Node.DevelopmentServer
{
    public static partial class Modify
    {
        /// <summary>
        /// Writes the state of the server, and beside it the file <c>UploadNodePackage.ps1</c> reads the address and the operator key from.
        /// </summary>
        /// <param name="developmentServerState">The state.</param>
        /// <param name="directory">The folder of the server; it is made when it is missing.</param>
        public static void Save(this DevelopmentServerState developmentServerState, string directory)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, Constants.FileName.State), JsonSerializer.Serialize(developmentServerState));
            File.WriteAllText(Path.Combine(directory, Constants.FileName.Operator), string.Create(CultureInfo.InvariantCulture, $"HostUri=http://localhost:{developmentServerState.Port}\nKey={developmentServerState.OperatorKey}\n"));
        }
    }
}
