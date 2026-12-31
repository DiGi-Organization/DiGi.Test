using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.xUnit
{
    public partial class Facts
    {
        private sealed class RetryAfterHandler(TimeSpan retryAfter) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                HttpResponseMessage result = new(HttpStatusCode.ServiceUnavailable);
                result.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
                return Task.FromResult(result);
            }
        }

        /// <summary>
        /// Verifies that a <c>Retry-After</c> longer than any timer takes is waited for, and stopped by the caller, instead of failing.
        /// </summary>
        [Fact]
        public async Task ResponseBytesAsync_RetryAfterTooLong()
        {
            using HttpClient httpClient = new(new RetryAfterHandler(TimeSpan.FromSeconds(99999999)));
            using CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromMilliseconds(200));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => httpClient.ResponseBytesAsync("http://localhost/", 1, TimeSpan.Zero, cancellationTokenSource.Token));
        }
    }
}
