using Microsoft.AspNetCore.Http;

namespace DiGi.Node.DevelopmentServer
{
    public static partial class Query
    {
        /// <summary>
        /// Says whether a route answers only to this computer: the routes of the account and of the operator. A machine on the network needs none of them.
        /// </summary>
        /// <param name="pathString">The path of the request.</param>
        /// <returns>True for a route of the account or the operator.</returns>
        public static bool IsLocalOnly(PathString pathString)
        {
            return pathString.StartsWithSegments("/node/user", System.StringComparison.OrdinalIgnoreCase) || pathString.StartsWithSegments("/node/admin", System.StringComparison.OrdinalIgnoreCase);
        }
    }
}
