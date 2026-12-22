using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Against the real routes: after pairing, the serial of the heartbeat leads the feed to the events of the machine; the pairing is history, a later decision is told with the name as text, and more events than one page holds are all read.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeEventServer_FeedReadsTheEventsOfTheMachineAfterPairing()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
            // Paused, so that every heartbeat is answered at once instead of being held. The server takes the name from it.
            const string displayName = "A<B> & \"C\"";
            NodeSettingOptions nodeSettingOptions = new() { Paused = true, DisplayName = displayName };
            NodeHeartbeatLoop nodeHeartbeatLoop = new(new FakeNodeMachine(), nodeSession, nodeWebAPIClient, () => nodeSettingOptions, nodeServerFixture.Clock, ParkedDelayAsync);
            using NodeEventFeed nodeEventFeed = new(nodeSession, nodeWebAPIClient, nodeServerFixture.DirectoryPath, nodeId, nodeServerFixture.Clock);

            using CancellationTokenSource cancellationTokenSource = new();
            Task task = Task.Run(() => nodeHeartbeatLoop.RunAsync(cancellationTokenSource.Token));
            try
            {
                await UntilAsync(() => nodeHeartbeatLoop.NodeHeartbeatResult is { Code: null });
                long eventSerial = nodeHeartbeatLoop.NodeHeartbeatResult!.EventSerial;
                Assert.True(eventSerial > 0, "The heartbeat names no event of the paired machine.");

                Assert.Empty(await nodeEventFeed.UpdateAsync(eventSerial, false));
                Assert.True(nodeEventFeed.IsRead);
                NodeEvent nodeEvent_Paired = Assert.Single(nodeEventFeed.NodeEvents()!);
                Assert.Equal(NodeEventType.NodePaired, nodeEvent_Paired.Type);
                Assert.Contains(nodeServerFixture.MachineName, nodeEvent_Paired.Text);
                Assert.False(nodeEventFeed.IsBehind(eventSerial));

                await nodeServerFixture.WriteOwnerEventAsync(nodeId, NodeEventType.NodeSandboxFailed, NodeEventSeverity.Decision);
                for (int i = 0; i < DiGi.Node.Constants.Limit.MaxTake; i++)
                {
                    await nodeServerFixture.WriteOwnerEventAsync(nodeId, NodeEventType.NodeKeyRenewed, NodeEventSeverity.Info);
                }

                nodeHeartbeatLoop.Signal();
                await UntilAsync(() => nodeHeartbeatLoop.NodeHeartbeatResult is NodeHeartbeatResult nodeHeartbeatResult && nodeHeartbeatResult.EventSerial > eventSerial);
                long eventSerial_New = nodeHeartbeatLoop.NodeHeartbeatResult!.EventSerial;

                int requests = nodeFaultHandler.Routes.Count(x => x == "node/events");
                NodeEvent nodeEvent_Decision = Assert.Single(await nodeEventFeed.UpdateAsync(eventSerial_New, false));

                Assert.Equal(2, nodeFaultHandler.Routes.Count(x => x == "node/events") - requests);
                Assert.Equal(DiGi.Node.Constants.Limit.MaxTake + 2, nodeEventFeed.NodeEvents()!.Count);
                Assert.False(nodeEventFeed.IsBehind(eventSerial_New));
                Assert.Contains(displayName, nodeEvent_Decision.Text);
                Assert.Equal(nodeEvent_Decision.Text, XDocument.Parse(DiGi.Node.UI.Query.ToastXml(nodeEvent_Decision)!).Descendants("text").Last().Value);
                Assert.Empty(await nodeEventFeed.UpdateAsync(eventSerial_New, false));
            }
            finally
            {
                await cancellationTokenSource.CancelAsync();
                try
                {
                    await task.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
    }
}
