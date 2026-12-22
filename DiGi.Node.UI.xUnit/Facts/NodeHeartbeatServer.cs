using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using System;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies against the real routes that the pairing sends the specification of the machine, so that the server has it before the first heartbeat.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatServer_PairingSendsTheSpecification()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);

            FakeNodeMachine fakeNodeMachine = new();
            NodePairingFlowResult nodePairingFlowResult = await nodeServerFixture.PairAsync(fakeNodeMachine);

            DiGi.Node.Classes.Node? node = await nodeServerFixture.Host.Converter.NodeAsync(nodePairingFlowResult.NodeId!.Value);
            Assert.NotNull(node);
            Assert.Equal(DiGi.Node.Query.SpecificationHash(fakeNodeMachine.Specification()), DiGi.Node.Query.SpecificationHash(node.Specification));
        }

        /// <summary>
        /// Verifies against the real routes that the heartbeat of a paired machine is accepted and stored with its name, budget, settings, load, specification and state, that the specification is sent once, and that a pause is stored as it happens.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatServer_StoresWhatTheMachineReports()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;

            FakeNodeMachine fakeNodeMachine = new() { OnBattery = true, Cpu = 37, Available = 12345 };
            NodeSettingOptions nodeSettingOptions = new() { DisplayName = "Studio", MaxCpuPercent = 50, MaxMemoryPercent = 40, OwnerJobsFirst = false };

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
            NodeHeartbeatLoop nodeHeartbeatLoop = new(fakeNodeMachine, nodeSession, nodeWebAPIClient, () => nodeSettingOptions, nodeServerFixture.Clock, ParkedDelayAsync);

            using CancellationTokenSource cancellationTokenSource = new();
            Task task = Task.Run(() => nodeHeartbeatLoop.RunAsync(cancellationTokenSource.Token));
            try
            {
                DiGi.Node.Classes.Node node = await StoredNodeAsync(nodeServerFixture, nodeId, x => x.State == NodeState.Busy);

                Assert.Equal(NodeBusyReason.OnBattery, node.BusyReason);
                Assert.Equal("Studio", node.DisplayName);
                Assert.Equal("0.1.0", node.AppVersion);
                Assert.Null(node.WorkerVersion);
                Assert.Null(node.RuntimeApi);
                Assert.Null(node.SandboxOk);
                Assert.Equal(16, node.Budget!.Threads);
                Assert.Equal(26214, node.Budget.MemoryMiB);
                Assert.Equal(50, node.Budget.DiskGiB);
                Assert.Equal(0, node.Budget.MaxConcurrentJobs);
                Assert.Equal(50, node.MaxCpuPercent);
                Assert.False(node.RunOnBattery);
                Assert.True(node.OnBattery);
                Assert.False(node.AcceptSharedJobs);
                Assert.False(node.OwnerJobsFirst);
                Assert.Equal(37, node.CpuPercent);
                Assert.Equal(12345, node.AvailableMemoryMiB);
                Assert.Equal(DiGi.Node.Query.SpecificationHash(fakeNodeMachine.Specification()), DiGi.Node.Query.SpecificationHash(node.Specification));

                await UntilAsync(() => nodeHeartbeatLoop.IsDelivered == true);
                NodeHeartbeatResult? nodeHeartbeatResult_First = nodeHeartbeatLoop.NodeHeartbeatResult;

                nodeSettingOptions = new() { Paused = true };
                nodeHeartbeatLoop.Signal();
                node = await StoredNodeAsync(nodeServerFixture, nodeId, x => x.State == NodeState.Paused);
                Assert.Equal(NodeBusyReason.Undefined, node.BusyReason);
                Assert.Null(node.DisplayName);

                await UntilAsync(() => !ReferenceEquals(nodeHeartbeatResult_First, nodeHeartbeatLoop.NodeHeartbeatResult));

                // The specification the server stored hashes as the one the tray computes.
                Assert.False(nodeHeartbeatLoop.NodeHeartbeatResult!.SpecificationRequested);
            }
            finally
            {
                await cancellationTokenSource.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            }

            // The server has the specification after the first heartbeat, so the second does not carry it.
            int[] indexes = [.. Enumerable.Range(0, nodeFaultHandler.Routes.Count).Where(x => nodeFaultHandler.Routes[x] == "node/heartbeat")];
            Assert.Equal(2, indexes.Length);
            Assert.NotNull(new NodeHeartbeatRequest(JsonNode.Parse(nodeFaultHandler.Bodies[indexes[0]]) as JsonObject).Specification);
            Assert.Null(new NodeHeartbeatRequest(JsonNode.Parse(nodeFaultHandler.Bodies[indexes[1]]) as JsonObject).Specification);
            Assert.Equal(NodeSessionState.Connected, nodeSession.State);
        }

        /// <summary>
        /// Verifies against the real routes that a machine removed while its heartbeat is held ends as removed and then stops asking.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatServer_RemovedMachineEndsRefused()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);

            // A pause passes at once until the machine counts as removed, then the loop stays in it.
            NodeHeartbeatLoop nodeHeartbeatLoop = new(new FakeNodeMachine(), nodeSession, nodeWebAPIClient, () => new NodeSettingOptions(), nodeServerFixture.Clock, (delay, cancellationToken) =>
            {
                if (delay == Timing.ActivityWatch || nodeSession.State == NodeSessionState.Refused)
                {
                    return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                nodeServerFixture.Clock.UtcNow += delay;
                return Task.CompletedTask;
            });

            using CancellationTokenSource cancellationTokenSource = new();
            Task task = Task.Run(() => nodeHeartbeatLoop.RunAsync(cancellationTokenSource.Token));
            try
            {
                await StoredNodeAsync(nodeServerFixture, nodeId, x => x.State == NodeState.Idle);
                await nodeServerFixture.RemoveMachineAsync(nodeId);

                // The held request ends by itself within the ten seconds of the server.
                await UntilAsync(() => nodeSession.State == NodeSessionState.Refused, 20);
                await UntilAsync(() => nodeHeartbeatLoop.IsDelivered == false);

                await Task.Delay(500);
                int count = nodeFaultHandler.Routes.Count;
                await Task.Delay(500);
                Assert.Equal(count, nodeFaultHandler.Routes.Count);
                Assert.Equal(NodeSessionState.Refused, Query.ConnectionState(nodeSession.State, nodeHeartbeatLoop.IsDelivered, nodeHeartbeatLoop.IsUpdateRequired));
                Assert.Equal(1, nodeFaultHandler.Routes.Count(x => x == "node/heartbeat"));
            }
            finally
            {
                await cancellationTokenSource.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            }
        }

        // No pause ever ends by itself: only a signal moves the loop on.
        private static Task ParkedDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        private static async Task<DiGi.Node.Classes.Node> StoredNodeAsync(NodeServerFixture nodeServerFixture, Guid nodeId, Func<DiGi.Node.Classes.Node, bool> func)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (true)
            {
                DiGi.Node.Classes.Node? result = await nodeServerFixture.Host.Converter.NodeAsync(nodeId);
                if (result is not null && func(result))
                {
                    return result;
                }

                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(8), "The machine row did not reach the expected state.");
                await Task.Delay(50);
            }
        }

        private static async Task UntilAsync(Func<bool> func, int seconds = 8)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!func())
            {
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(seconds), "The expected state was not reached.");
                await Task.Delay(50);
            }
        }
    }
}
