using Microsoft.AspNetCore.Http;
using System.Net;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies how <see cref="Query.CallerAsync"/> names a caller: by address when no account is named or the token is not known, and by <c>key</c> and address when an access key is sent.
        /// </summary>
        [Fact]
        public async Task Query_CallerAsync()
        {
            DefaultHttpContext httpContext = new();
            httpContext.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.1");

            Assert.Equal("anonymous 192.0.2.1", await httpContext.CallerAsync(null));

            httpContext.Request.Headers.Authorization = "Bearer digi_pat_unknown";
            Assert.Equal("anonymous 192.0.2.1", await httpContext.CallerAsync(null));

            httpContext.Request.Headers["key"] = "value";
            Assert.Equal("key 192.0.2.1", await httpContext.CallerAsync(null));
        }
    }
}
