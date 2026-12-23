namespace DiGi.Node.DevelopmentServer.Constants
{
    /// <summary>
    /// The values used when a command names none.
    /// </summary>
    public static class Default
    {
        /// <summary>
        /// The port of the server, the one the trial in the documents talks to.
        /// </summary>
        public const int Port = 5297;

        /// <summary>
        /// The id of the only account. It exists nowhere else.
        /// </summary>
        public const int UserId = 1;

        /// <summary>
        /// The address of the only account.
        /// </summary>
        public const string Email = "node-development@example.test";

        /// <summary>
        /// The package the command run starts.
        /// </summary>
        public const string PackageName = "digi.canary";
    }
}
