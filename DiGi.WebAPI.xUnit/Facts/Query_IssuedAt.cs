using System;
using System.Globalization;
using System.Security.Claims;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Query.IssuedAt(ClaimsPrincipal?)"/>: a readable <c>iat</c> claim gives its time; a missing, unreadable, negative or overflowing one gives null.
        /// </summary>
        [Fact]
        public void Query_IssuedAt()
        {
            DateTimeOffset dateTimeOffset = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

            Assert.Equal(dateTimeOffset, Principal("iat", dateTimeOffset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)).IssuedAt());

            Assert.Null(((ClaimsPrincipal?)null).IssuedAt());
            Assert.Null(new ClaimsPrincipal(new ClaimsIdentity()).IssuedAt());
            foreach (string value in new string[] { string.Empty, "now", "-1", "1.5", "99999999999999999999", long.MaxValue.ToString(CultureInfo.InvariantCulture) })
            {
                Assert.Null(Principal("iat", value).IssuedAt());
            }

            static ClaimsPrincipal Principal(string type, string value)
            {
                return new ClaimsPrincipal(new ClaimsIdentity([new Claim(type, value)]));
            }
        }
    }
}
