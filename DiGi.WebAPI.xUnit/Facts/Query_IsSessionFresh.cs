using System;
using System.Globalization;
using System.Security.Claims;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The JWT registered claim <c>auth_time</c>, named here in words because this project takes no dependency on the identity packages.
        /// </summary>
        private const string AuthTimeClaimName = "auth_time";

        /// <summary>
        /// Tests <see cref="Query.IsSessionFresh(ClaimsPrincipal?, int, DateTimeOffset?)"/>: a sign-in up to the limit is fresh, one past it is not; a missing, unreadable, negative, overflowing or future time is never fresh; and the renamed form of the claim is read too. Moved here from <c>DiGi.User.WebAPI.xUnit</c> with the method it tests (DiGi-Organization/DiGi.Node#6).
        /// </summary>
        [Fact]
        public void Query_IsSessionFresh()
        {
            DateTimeOffset now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

            Assert.True(Principal(AuthTimeClaimName, Seconds(now)).IsSessionFresh(60, now));
            Assert.True(Principal(AuthTimeClaimName, Seconds(now.AddMinutes(-60))).IsSessionFresh(60, now));
            Assert.False(Principal(AuthTimeClaimName, Seconds(now.AddMinutes(-60).AddSeconds(-1))).IsSessionFresh(60, now));
            Assert.False(Principal(AuthTimeClaimName, Seconds(now.AddSeconds(1))).IsSessionFresh(60, now));
            Assert.True(Principal(ClaimTypes.AuthenticationInstant, Seconds(now)).IsSessionFresh(60, now));

            Assert.False(((ClaimsPrincipal?)null).IsSessionFresh(60, now));
            Assert.False(new ClaimsPrincipal(new ClaimsIdentity()).IsSessionFresh(60, now));
            foreach (string value in new string[] { string.Empty, "now", "-1", "1.5", "99999999999999999999", long.MaxValue.ToString(CultureInfo.InvariantCulture) })
            {
                Assert.False(Principal(AuthTimeClaimName, value).IsSessionFresh(60, now));
            }

            static ClaimsPrincipal Principal(string type, string value)
            {
                return new ClaimsPrincipal(new ClaimsIdentity([new Claim(type, value)]));
            }

            static string Seconds(DateTimeOffset dateTimeOffset)
            {
                return dateTimeOffset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            }
        }
    }
}
