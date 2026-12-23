using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a status 0, then a 503 and then a success are retried in order: the success is returned after 3 tries and 2 delays.
        /// </summary>
        [Fact]
        public async Task NodeDownloader_Success()
        {
            List<TimeSpan> delays = [];
            int tries = 0;
            using NodeDownloader nodeDownloader = new((timeSpan, cancellationToken) =>
            {
                delays.Add(timeSpan);
                return Task.CompletedTask;
            });

            NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await nodeDownloader.SendAsync<NodeTransfer>((cancellationToken) =>
            {
                tries++;
                int statusCode = tries switch
                {
                    1 => 0,
                    2 => 503,
                    _ => 200
                };
                NodeTransfer? value = statusCode == 200 ? new NodeTransfer(1) : null;
                return Task.FromResult(new NodeWebAPIResult<NodeTransfer>(statusCode, value, null, null, null));
            });

            Assert.Equal(200, nodeWebAPIResult.StatusCode);
            Assert.Equal(3, tries);
            Assert.Equal(2, delays.Count);
        }

        /// <summary>
        /// Verifies that a refusal that stays (403, 404, 410, 413, 426) ends the download at once: 1 try and no delay.
        /// </summary>
        [Fact]
        public async Task NodeDownloader_LastingRefusals()
        {
            foreach (int statusCode in new[] { 403, 404, 410, 413, 426 })
            {
                List<TimeSpan> delays = [];
                int tries = 0;
                using NodeDownloader nodeDownloader = new((timeSpan, cancellationToken) =>
                {
                    delays.Add(timeSpan);
                    return Task.CompletedTask;
                });

                NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await nodeDownloader.SendAsync<NodeTransfer>((cancellationToken) =>
                {
                    tries++;
                    return Task.FromResult(new NodeWebAPIResult<NodeTransfer>(statusCode, null, null, null, null));
                });

                Assert.Equal(statusCode, nodeWebAPIResult.StatusCode);
                Assert.Equal(1, tries);
                Assert.Empty(delays);
            }
        }

        /// <summary>
        /// Verifies that a 500 ends the download at the tenth refusal (10 tries, 9 delays), that a status 0 never ends it by count (success at try 30), and that progress through func_Length keeps it going until the success (try 30).
        /// </summary>
        [Fact]
        public async Task NodeDownloader_Errors()
        {
            List<TimeSpan> delays = [];
            int tries = 0;
            using NodeDownloader nodeDownloader = new((timeSpan, cancellationToken) =>
            {
                delays.Add(timeSpan);
                return Task.CompletedTask;
            });

            NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await nodeDownloader.SendAsync<NodeTransfer>((cancellationToken) =>
            {
                tries++;
                return Task.FromResult(new NodeWebAPIResult<NodeTransfer>(500, null, null, null, null));
            });
            Assert.Equal(500, nodeWebAPIResult.StatusCode);
            Assert.Equal(10, tries);
            Assert.Equal(9, delays.Count);

            tries = 0;
            delays.Clear();
            nodeWebAPIResult = await nodeDownloader.SendAsync<NodeTransfer>((cancellationToken) =>
            {
                tries++;
                int statusCode = tries < 30 ? 0 : 200;
                NodeTransfer? value = statusCode == 200 ? new NodeTransfer(1) : null;
                return Task.FromResult(new NodeWebAPIResult<NodeTransfer>(statusCode, value, null, null, null));
            });
            Assert.Equal(200, nodeWebAPIResult.StatusCode);
            Assert.Equal(30, tries);
            Assert.Equal(29, delays.Count);

            tries = 0;
            delays.Clear();
            nodeWebAPIResult = await nodeDownloader.SendAsync<NodeTransfer>((cancellationToken) =>
            {
                tries++;
                int statusCode = tries < 30 ? 500 : 200;
                NodeTransfer? value = statusCode == 200 ? new NodeTransfer(1) : null;
                return Task.FromResult(new NodeWebAPIResult<NodeTransfer>(statusCode, value, null, null, null));
            }, () => tries);
            Assert.Equal(200, nodeWebAPIResult.StatusCode);
            Assert.Equal(30, tries);
            Assert.Equal(29, delays.Count);
        }

        /// <summary>
        /// Verifies that a Retry-After of an answer sets the only delay: 30 seconds stays 30 seconds, 3 days is capped at Timing.LongestRetryAfter.
        /// </summary>
        [Fact]
        public async Task NodeDownloader_RetryAfter()
        {
            foreach ((TimeSpan retryAfter, TimeSpan expected) in new[] { (TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)), (TimeSpan.FromDays(3), DiGi.Node.UI.Constants.Timing.LongestRetryAfter) })
            {
                List<TimeSpan> delays = [];
                int tries = 0;
                using NodeDownloader nodeDownloader = new((timeSpan, cancellationToken) =>
                {
                    delays.Add(timeSpan);
                    return Task.CompletedTask;
                });

                NodeWebAPIResult<NodeTransfer> nodeWebAPIResult = await nodeDownloader.SendAsync<NodeTransfer>((cancellationToken) =>
                {
                    tries++;
                    int statusCode = tries == 1 ? 503 : 200;
                    NodeTransfer? value = statusCode == 200 ? new NodeTransfer(1) : null;
                    return Task.FromResult(new NodeWebAPIResult<NodeTransfer>(statusCode, value, null, null, statusCode == 503 ? retryAfter : null));
                });

                Assert.Equal(200, nodeWebAPIResult.StatusCode);
                Assert.Equal(2, tries);
                Assert.Single(delays);
                Assert.Equal(expected, delays[0]);
            }
        }
    }
}