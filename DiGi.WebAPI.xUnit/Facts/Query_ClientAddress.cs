using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Http;
using System.Net;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests which address a request is counted against - the cases of DiGi.User.WebAPI.xUnit's
        /// SignInAttemptLimiter_ClientAddress and SignInAttemptLimiter_ClientAddress_Relay, moved to the shared rule
        /// with its options (DiGi-Organization/DiGi.WebAPI#9). <c>CF-Connecting-IP</c> is read only from a trusted
        /// proxy, so a caller that sends the header without being one is counted where it came from instead of where
        /// it claims to have come from; <c>X-DiGi-Client-IP</c> is read only from a trusted relay - straight from the
        /// connection or behind the proxy, which is how a relay under Cloudflare arrives - and never from a trusted
        /// proxy, since every public request arrives from it. The default trusts nobody, a header that names no
        /// address is ignored even from a trusted peer, the IPv4-mapped form of an address is the same key as its
        /// plain form, and a request that arrives without an address counts against none.
        /// </summary>
        [Fact]
        public void Query_ClientAddress()
        {
            // The default: no peer is trusted, so no header is read and the address the request arrives from is
            // what it is counted against - with no options at all and with the defaults both say the same.
            DefaultHttpContext defaultHttpContext = new();
            defaultHttpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
            defaultHttpContext.Request.Headers["CF-Connecting-IP"] = "198.51.100.9";

            Assert.Equal("203.0.113.7", Query.ClientAddress(defaultHttpContext, null));
            Assert.Equal("203.0.113.7", Query.ClientAddress(defaultHttpContext, new ClientAddressOptions()));

            // The deployment names its own proxy: the header of that peer is accepted.
            ClientAddressOptions clientAddressOptions_Proxy = new() { TrustedProxies = ["203.0.113.7"] };
            Assert.Equal("198.51.100.9", Query.ClientAddress(defaultHttpContext, clientAddressOptions_Proxy));

            // A header that does not name an address is ignored even from a trusted peer.
            defaultHttpContext.Request.Headers["CF-Connecting-IP"] = "not-an-address";
            Assert.Equal("203.0.113.7", Query.ClientAddress(defaultHttpContext, clientAddressOptions_Proxy));

            // A request that arrives without an address counts against none.
            Assert.Null(Query.ClientAddress(new DefaultHttpContext(), clientAddressOptions_Proxy));

            // A relay that reaches the service directly: its own header names the browser it signed in for.
            DefaultHttpContext defaultHttpContext_Direct = new();
            defaultHttpContext_Direct.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.20");
            defaultHttpContext_Direct.Request.Headers["X-DiGi-Client-IP"] = "198.51.100.9";

            Assert.Equal("192.0.2.20", Query.ClientAddress(defaultHttpContext_Direct, null));
            Assert.Equal("198.51.100.9", Query.ClientAddress(defaultHttpContext_Direct, new ClientAddressOptions { TrustedRelays = ["192.0.2.20"] }));
            Assert.Equal("192.0.2.20", Query.ClientAddress(defaultHttpContext_Direct, new ClientAddressOptions { TrustedRelays = ["192.0.2.21"] }));

            // A header that does not name an address is ignored even from a trusted relay.
            defaultHttpContext_Direct.Request.Headers["X-DiGi-Client-IP"] = "not-an-address";
            Assert.Equal("192.0.2.20", Query.ClientAddress(defaultHttpContext_Direct, new ClientAddressOptions { TrustedRelays = ["192.0.2.20"] }));

            // A relay behind Cloudflare: the reverse proxy is the peer, Cloudflare's CF-Connecting-IP names the
            // relay, and the relay's own header names the browser.
            DefaultHttpContext defaultHttpContext_Proxied = new();
            defaultHttpContext_Proxied.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
            defaultHttpContext_Proxied.Request.Headers["CF-Connecting-IP"] = "203.0.113.50";
            defaultHttpContext_Proxied.Request.Headers["X-DiGi-Client-IP"] = "198.51.100.9";

            ClientAddressOptions clientAddressOptions_Relay = new() { TrustedProxies = ["192.0.2.1"], TrustedRelays = ["203.0.113.50"] };
            Assert.Equal("198.51.100.9", Query.ClientAddress(defaultHttpContext_Proxied, clientAddressOptions_Relay));

            // A caller that is not the relay sends the same header through the proxy: counted where Cloudflare saw it.
            defaultHttpContext_Proxied.Request.Headers["CF-Connecting-IP"] = "203.0.113.66";
            Assert.Equal("203.0.113.66", Query.ClientAddress(defaultHttpContext_Proxied, clientAddressOptions_Relay));

            // Without the proxy trusted, the first step resolves the proxy itself; listing the proxy as a relay
            // would trust every public caller's header, so a trusted proxy is never taken as a relay.
            DefaultHttpContext defaultHttpContext_Proxy = new();
            defaultHttpContext_Proxy.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
            defaultHttpContext_Proxy.Request.Headers["X-DiGi-Client-IP"] = "198.51.100.9";

            Assert.Equal("192.0.2.1", Query.ClientAddress(defaultHttpContext_Proxy, new ClientAddressOptions { TrustedProxies = ["192.0.2.1"], TrustedRelays = ["192.0.2.1"] }));

            // IPv4-mapped IPv6 and the plain form are one key: one host is counted against one counter whatever
            // form its address arrives in - here the mapped peer matches the plain entry of the proxy list.
            DefaultHttpContext defaultHttpContext_Mapped = new();
            defaultHttpContext_Mapped.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.7");
            defaultHttpContext_Mapped.Request.Headers["CF-Connecting-IP"] = "198.51.100.9";

            Assert.Equal("203.0.113.7", Query.ClientAddress(defaultHttpContext_Mapped, null));
            Assert.Equal("198.51.100.9", Query.ClientAddress(defaultHttpContext_Mapped, clientAddressOptions_Proxy));
        }
    }
}
