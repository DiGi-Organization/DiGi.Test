namespace DiGi.Node.DevelopmentServer.Constants
{
    /// <summary>
    /// The names of the files and folders of the server in the git-ignored <c>user files</c>.
    /// </summary>
    public static class FileName
    {
        /// <summary>
        /// The connection to the database of the server.
        /// </summary>
        public const string Configuration = "Node_PostgreSQL_Development.conf";

        /// <summary>
        /// The folder of everything the server keeps between two starts.
        /// </summary>
        public const string Directory = "Node_DevelopmentServer";

        /// <summary>
        /// The keys and the port.
        /// </summary>
        public const string State = "State.json";

        /// <summary>
        /// The address and the operator key in the form <c>UploadNodePackage.ps1</c> reads.
        /// </summary>
        public const string Operator = "Node_WebAPI.conf";
    }
}
