using DiGi.User.WebAPI.Classes;
using Microsoft.AspNetCore.Http;
using System;
using System.Net;

namespace DiGi.User.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the counters of <see cref="SignInAttemptLimiter"/> against a clock the fact controls: nine failures for one account and address are within the limit and the tenth is not; fifty failures for one address are within it and the fiftieth is not, with every account used to reach it still below its own ten - so the two limits are separate and the shared one is the address's; a window that has passed counts nothing, so an account is never locked; and a <c>CF-Connecting-IP</c> header is read only from a trusted peer, so a caller cannot choose which counter it is counted against by sending one.
        /// </summary>
        [Fact]
        public void SignInAttemptLimiter_Limits()
        {
            TestTimeProvider testTimeProvider = new();
            SignInAttemptLimiter signInAttemptLimiter = new(null, testTimeProvider);

            // Ten failures for an account and an address together: the first nine are within the limit, the tenth
            // is answered with a wait rather than with a refusal the caller could ignore.
            for (int i = 1; i <= 9; i++)
            {
                Assert.Null(signInAttemptLimiter.RecordFailure("203.0.113.7", "anna@example.test"));
            }

            TimeSpan? retryAfter = signInAttemptLimiter.RecordFailure("203.0.113.7", "anna@example.test");
            Assert.NotNull(retryAfter);
            Assert.True(retryAfter > TimeSpan.Zero && retryAfter <= Constants.SignIn.Window);

            // Another account from the same address has its own counter, so it is still within its own ten.
            Assert.Null(signInAttemptLimiter.RecordFailure("203.0.113.7", "bob@example.test"));

            // Fifty failures for one address, spread over nine accounts so that no account reaches its own ten:
            // the limit that fires is the address's, and it fires at fifty.
            int failures = 0;
            for (int i = 0; failures < 49; i++)
            {
                for (int j = 0; j < 9 && failures < 49; j++)
                {
                    Assert.Null(signInAttemptLimiter.RecordFailure("198.51.100.1", $"user{i % 9}@example.test"));
                    failures++;
                }
            }

            Assert.NotNull(signInAttemptLimiter.RecordFailure("198.51.100.1", "user0@example.test"));

            // The window passes: the same account and the same address count nothing again, so failures never
            // disable an account beyond the window - which is what keeps one caller from locking another out.
            testTimeProvider.UtcNow = testTimeProvider.UtcNow.Add(Constants.SignIn.Window).AddSeconds(1);
            Assert.Null(signInAttemptLimiter.RecordFailure("203.0.113.7", "anna@example.test"));
            Assert.Null(signInAttemptLimiter.RecordFailure("198.51.100.1", "user0@example.test"));
        }

        /// <summary>
        /// Tests which address a request is counted against: <c>CF-Connecting-IP</c> is read only when the request
        /// arrives from a peer named as the deployment's own relay or proxy, so a caller that sends the header
        /// without being one is counted where it came from instead of where it claims to have come from. The
        /// default trusts nobody, a header that does not name an address is ignored even from a trusted peer, and
        /// a request that arrives without an address counts against none.
        /// </summary>
        [Fact]
        public void SignInAttemptLimiter_ClientAddress()
        {
            DefaultHttpContext defaultHttpContext = new();
            defaultHttpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
            defaultHttpContext.Request.Headers["CF-Connecting-IP"] = "198.51.100.9";

            // The default: no peer is trusted, so the header is read from nobody and the address the request
            // arrives from is what it is counted against.
            Assert.Equal("203.0.113.7", new SignInAttemptLimiter().ClientAddress(defaultHttpContext));

            // The deployment names its own relay: the header of that peer is accepted.
            Assert.Equal("198.51.100.9", new SignInAttemptLimiter(["203.0.113.7"]).ClientAddress(defaultHttpContext));

            // A header that does not name an address is ignored even from a trusted peer.
            defaultHttpContext.Request.Headers["CF-Connecting-IP"] = "not-an-address";
            Assert.Equal("203.0.113.7", new SignInAttemptLimiter(["203.0.113.7"]).ClientAddress(defaultHttpContext));

            // A request that arrives without an address counts against none.
            Assert.Null(new SignInAttemptLimiter(["203.0.113.7"]).ClientAddress(new DefaultHttpContext()));
        }

        /// <summary>
        /// Tests the relay step of the address rule (DiGi-Organization/DiGi.User.WebAPI.UI#18): <c>X-DiGi-Client-IP</c>
        /// is read only when the address the first step resolved is a trusted relay - straight from the connection,
        /// or as the <c>CF-Connecting-IP</c> of a trusted proxy, which is how a relay behind Cloudflare arrives. It is
        /// ignored from anyone else, by default, when it names no address, and from a trusted proxy that is also
        /// listed as a relay, since every public request arrives from that proxy.
        /// </summary>
        [Fact]
        public void SignInAttemptLimiter_ClientAddress_Relay()
        {
            // A relay that reaches the service directly.
            DefaultHttpContext defaultHttpContext_Direct = new();
            defaultHttpContext_Direct.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.20");
            defaultHttpContext_Direct.Request.Headers["X-DiGi-Client-IP"] = "198.51.100.9";

            Assert.Equal("192.0.2.20", new SignInAttemptLimiter().ClientAddress(defaultHttpContext_Direct));
            Assert.Equal("198.51.100.9", new SignInAttemptLimiter(trustedRelays: ["192.0.2.20"]).ClientAddress(defaultHttpContext_Direct));
            Assert.Equal("192.0.2.20", new SignInAttemptLimiter(trustedRelays: ["192.0.2.21"]).ClientAddress(defaultHttpContext_Direct));

            // A header that does not name an address is ignored even from a trusted relay.
            defaultHttpContext_Direct.Request.Headers["X-DiGi-Client-IP"] = "not-an-address";
            Assert.Equal("192.0.2.20", new SignInAttemptLimiter(trustedRelays: ["192.0.2.20"]).ClientAddress(defaultHttpContext_Direct));

            // A relay behind Cloudflare: the reverse proxy is the peer, Cloudflare's CF-Connecting-IP names the
            // relay, and the relay's own header names the browser.
            DefaultHttpContext defaultHttpContext_Proxied = new();
            defaultHttpContext_Proxied.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
            defaultHttpContext_Proxied.Request.Headers["CF-Connecting-IP"] = "203.0.113.50";
            defaultHttpContext_Proxied.Request.Headers["X-DiGi-Client-IP"] = "198.51.100.9";

            Assert.Equal("198.51.100.9", new SignInAttemptLimiter(["192.0.2.1"], trustedRelays: ["203.0.113.50"]).ClientAddress(defaultHttpContext_Proxied));

            // A caller that is not the relay sends the same header through the proxy: counted where Cloudflare saw it.
            defaultHttpContext_Proxied.Request.Headers["CF-Connecting-IP"] = "203.0.113.66";
            Assert.Equal("203.0.113.66", new SignInAttemptLimiter(["192.0.2.1"], trustedRelays: ["203.0.113.50"]).ClientAddress(defaultHttpContext_Proxied));

            // Without the proxy trusted, the first step resolves the proxy itself; listing the proxy as a relay
            // would trust every public caller's header, so a trusted proxy is never taken as a relay.
            DefaultHttpContext defaultHttpContext_Proxy = new();
            defaultHttpContext_Proxy.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");
            defaultHttpContext_Proxy.Request.Headers["X-DiGi-Client-IP"] = "198.51.100.9";

            Assert.Equal("192.0.2.1", new SignInAttemptLimiter(["192.0.2.1"], trustedRelays: ["192.0.2.1"]).ClientAddress(defaultHttpContext_Proxy));
        }

        /// <summary>
        /// A clock the fact controls, so a fifteen minute window can be waited out without waiting.
        /// </summary>
        private sealed class TestTimeProvider : TimeProvider
        {
            public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;

            public override DateTimeOffset GetUtcNow()
            {
                return UtcNow;
            }
        }
    }
}
