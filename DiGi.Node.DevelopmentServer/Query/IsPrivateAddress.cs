using System.Net;
using System.Net.Sockets;

namespace DiGi.Node.DevelopmentServer
{
    public static partial class Query
    {
        /// <summary>
        /// Says whether the server may listen on an address: a private IPv4 address (10.x, 172.16-31.x, 192.168.x), as <c>PackNode.ps1 -TrialServer</c> accepts it. The connection is not encrypted, so nothing public passes, and no "all addresses" either.
        /// </summary>
        /// <param name="address">The address.</param>
        /// <returns>True for a private address in its usual form.</returns>
        public static bool IsPrivateAddress(string? address)
        {
            if (!IPAddress.TryParse(address, out IPAddress? iPAddress) || iPAddress.AddressFamily != AddressFamily.InterNetwork || iPAddress.ToString() != address)
            {
                return false;
            }

            byte[] bytes = iPAddress.GetAddressBytes();
            return bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168);
        }
    }
}
