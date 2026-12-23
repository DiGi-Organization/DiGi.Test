namespace DiGi.Node.DevelopmentServer.Classes
{
    /// <summary>
    /// What the server keeps between two starts, so that a restart changes nothing for the machines and the commands: its keys and its port.
    /// </summary>
    public sealed class DevelopmentServerState
    {
        /// <summary>
        /// Gets or sets the key that signs the sessions of the account.
        /// </summary>
        public string SessionKey { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the key of the operator routes.
        /// </summary>
        public string OperatorKey { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the public half of the trial key whose packages the server accepts, <c>trial-name|public key</c>.
        /// </summary>
        public string? TrialKey { get; set; }

        /// <summary>
        /// Gets or sets the port.
        /// </summary>
        public int Port { get; set; } = Constants.Default.Port;
    }
}
