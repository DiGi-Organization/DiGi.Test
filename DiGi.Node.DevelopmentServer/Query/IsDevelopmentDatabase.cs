using DiGi.PostgreSQL.Classes;
using System;

namespace DiGi.Node.DevelopmentServer
{
    public static partial class Query
    {
        /// <summary>
        /// Says whether the server may use a database: one on this computer whose name ends with <c>_development</c>. The timer of the service changes and deletes rows, so it must never run on the real database or on one the facts use.
        /// </summary>
        /// <param name="connectionData">The connection.</param>
        /// <returns>True when it may be used.</returns>
        public static bool IsDevelopmentDatabase(ConnectionData? connectionData)
        {
            return connectionData?.Host is "localhost" or "127.0.0.1" or "::1" && connectionData.Database?.EndsWith("_development", StringComparison.OrdinalIgnoreCase) == true;
        }
    }
}
