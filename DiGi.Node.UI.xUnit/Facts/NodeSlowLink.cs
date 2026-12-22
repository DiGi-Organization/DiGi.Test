using DiGi.Node.Enums;
using DiGi.Node.UI.Constants;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// On a slow link (8 s of latency, 100 bytes a second) with one renewal lost and one answer lost, the lease of 120 s is kept for minutes of work, the worker is not stopped, and each transition changes the job once.
        /// </summary>
        [MediumFact]
        public async Task NodeSlowLink_RenewalsAreLateAndTheLeaseIsKept()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Server.Latency = TimeSpan.FromSeconds(8);
            nodeJobHarness.Server.BytesPerSecond = 100;

            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            nodeJobHarness.Offer();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob.Id) is not null && fakeNodeJob.Status == NodeJobStatus.Running, "The worker did not start over the slow link.", 120);
            FakeNodeWorker fakeNodeWorker = nodeJobHarness.Host.Worker(fakeNodeJob.Id)!;

            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Drop);
            nodeJobHarness.Server.Fault("progress", FakeNodeFault.Lose);
            for (int i = 0; i < 10; i++)
            {
                fakeNodeWorker.Report(i, 10, "tile", [new string('a', 200)]);
                await nodeJobHarness.AdvanceAsync(30);
                Assert.Equal(NodeJobStatus.Running, fakeNodeJob.Status);
            }

            List<FakeNodeRequest> fakeNodeRequests = nodeJobHarness.Server.Of("progress");
            Assert.True(fakeNodeRequests.Count >= 8);

            // Late, but never a lease apart: the longest gap between two renewals the server received.
            List<DateTimeOffset> dateTimeOffsets = [.. fakeNodeRequests.Where(x => x.Status == 200).Select(x => x.At)];
            TimeSpan gap = dateTimeOffsets.Zip(dateTimeOffsets.Skip(1), (x, y) => y - x).Max();
            Assert.True(gap > Timing.LeaseRenewal);
            Assert.True(gap < TimeSpan.FromSeconds(fakeNodeJob.LeaseSeconds));

            nodeJobHarness.Server.Fault("complete", FakeNodeFault.Lose);
            fakeNodeWorker.Complete();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("complete").Count >= 2 && !nodeJobHarness.Manager.IsRunning, "The result was not confirmed.", 120);

            Assert.Equal(NodeJobStatus.Succeeded, fakeNodeJob.Status);
            Assert.Equal(0, fakeNodeJob.LeaseExpiries);
            Assert.False(fakeNodeWorker.IsKilled);
            Assert.Equal(0, fakeNodeWorker.Cancels);
            Assert.All(new[] { "claim", "start", "complete" }, x => Assert.Equal(1, fakeNodeJob.AppliedCount(x)));
            Assert.Equal(0, fakeNodeJob.AppliedCount("resume"));
            Assert.Equal(0, fakeNodeJob.AppliedCount("abandon"));
        }
    }
}
