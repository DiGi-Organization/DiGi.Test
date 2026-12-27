using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.IO;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A connected machine whose sandbox check failed counts as disconnected, whatever else holds; paused and a lost connection come first.
        /// </summary>
        [Fact]
        public void NodeHeldJob_SandboxFailedIsDisconnected()
        {
            Assert.Equal(NodeTrayState.Disconnected, DiGi.Node.UI.Query.TrayState(NodeSessionState.Connected, false, false, NodeBusyReason.Undefined, false, true));
            Assert.Equal(NodeTrayState.Disconnected, DiGi.Node.UI.Query.TrayState(NodeSessionState.Connected, false, true, NodeBusyReason.OnBattery, true, true));
            Assert.Equal(NodeTrayState.Paused, DiGi.Node.UI.Query.TrayState(NodeSessionState.Connected, true, false, NodeBusyReason.Undefined, false, true));
            Assert.Equal(DiGi.Node.UI.Query.TrayState(NodeSessionState.Refused, false), DiGi.Node.UI.Query.TrayState(NodeSessionState.Refused, false, false, NodeBusyReason.Undefined, false, true));

            RunSta(() =>
            {
                MainWindow mainWindow = new();
                mainWindow.SetData(new NodeSettingOptions(), null, true);
                mainWindow.SetSessionState(NodeSessionState.Connected);

                mainWindow.SetWorkerHost(true, false);
                Assert.True(mainWindow.IsSandboxFailed);
                Assert.Equal(NodeTrayState.Disconnected, mainWindow.TrayState);
                Assert.Equal("Sandbox check failed", mainWindow.StateText);

                mainWindow.SetSessionState(NodeSessionState.Offline);
                Assert.Equal(DiGi.Node.UI.Query.StateText(NodeSessionState.Offline), mainWindow.StateText);

                mainWindow.SetSessionState(NodeSessionState.Connected);
                foreach ((bool hasWorkerHost, bool? sandboxOk) in new (bool, bool?)[] { (true, true), (true, null), (false, false) })
                {
                    mainWindow.SetWorkerHost(hasWorkerHost, sandboxOk);
                    Assert.False(mainWindow.IsSandboxFailed);
                    Assert.Equal(NodeTrayState.Available, mainWindow.TrayState);
                }

                mainWindow.Close();
                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// The leftover sandbox profiles are deleted once for each start of the tray, before any worker, also before the worker of a job that is resumed; a refusal of Windows stops no job.
        /// </summary>
        [MediumFact]
        public async Task NodeHeldJob_LeftoverProfilesGoBeforeTheFirstWorker()
        {
            foreach (bool isFailing in new[] { false, true })
            {
                await LeftoverProfilesAsync(isFailing);
            }
        }

        // One tray that starts with an interrupted job; isFailing says whether the deletion of the profiles throws.
        private static async Task LeftoverProfilesAsync(bool isFailing)
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Host.LeftoverDeleteFails = isFailing;
            FakeNodeJob fakeNodeJob = SeedInterruptedJob(nodeJobHarness);
            Assert.Empty(nodeJobHarness.Host.LeftoverDeletes);

            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob.Id) is not null);
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Equal([0], nodeJobHarness.Host.LeftoverDeletes);

            FakeNodeJob fakeNodeJob_Claimed = nodeJobHarness.Server.Offer();
            await nodeJobHarness.RunJobsAsync(fakeNodeJob_Claimed);
            Assert.Equal([0], nodeJobHarness.Host.LeftoverDeletes);

            nodeJobHarness.Restart();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.TickAsync();
            Assert.Equal(2, nodeJobHarness.Host.LeftoverDeletes.Count);
        }

        /// <summary>
        /// The jobs say to the session whether one is held: while a worker runs or an interrupted job waits to be resumed, not before, not after, and not once the manager is disposed.
        /// </summary>
        [MediumFact]
        public async Task NodeHeldJob_TheJobsSayWhetherOneIsHeld()
        {
            await using NodeJobHarness nodeJobHarness = new();
            await nodeJobHarness.TickAsync();
            Assert.False(nodeJobHarness.Session.IsJobHeld);

            (_, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            await nodeJobHarness.TickAsync();
            Assert.True(nodeJobHarness.Session.IsJobHeld);

            fakeNodeWorker.Complete();
            await nodeJobHarness.UntilAsync(() => !nodeJobHarness.Session.IsJobHeld, "An ended job still counts as held.");

            nodeJobHarness.Manager.Dispose();
            SeedInterruptedJob(nodeJobHarness);
            nodeJobHarness.Server.Fault("resume", FakeNodeFault.Refuse, 100, 503);
            nodeJobHarness.Restart();
            await nodeJobHarness.TickAsync();
            Assert.True(nodeJobHarness.Session.IsJobHeld);

            nodeJobHarness.Manager.Dispose();
            Assert.False(nodeJobHarness.Session.IsJobHeld);
        }

        /// <summary>
        /// A finished result that waits in the outbox keeps the job held, also after a start of the tray, so that a machine that lost its network during a job asks again within 60 s and not after 5 minutes.
        /// </summary>
        [MediumFact]
        public async Task NodeHeldJob_AWaitingResultKeepsTheJobHeld()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Server.Fault("complete", FakeNodeFault.Refuse, 1000, 503);

            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            fakeNodeWorker.Complete();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("complete").Count > 1);
            await nodeJobHarness.TickAsync();
            Assert.True(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
            Assert.True(nodeJobHarness.Session.IsJobHeld);

            nodeJobHarness.Restart();
            await nodeJobHarness.TickAsync();
            Assert.True(nodeJobHarness.Session.IsJobHeld);
        }

        /// <summary>
        /// While a job is held the session asks again after 1 s, doubled up to 60 s, also after a Retry-After; without one it returns to the long waits.
        /// </summary>
        [Fact]
        public async Task NodeHeldJob_SessionRetriesQuickly()
        {
            await StubSessionAsync(async (nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                nodeSession.IsJobHeld = true;
                stubNodeServer.Status = 503;

                foreach (double seconds in new double[] { 1, 2, 4, 8, 16, 32, 60, 60 })
                {
                    await nodeSession.GetTokenAsync();
                    Assert.InRange((nodeSession.NextAttemptAt!.Value - nodeTestClock.UtcNow).TotalSeconds, seconds * 0.8, seconds);
                    nodeTestClock.UtcNow = nodeSession.NextAttemptAt!.Value;
                }

                stubNodeServer.RetryAfter = TimeSpan.FromMinutes(20);
                await nodeSession.GetTokenAsync();
                Assert.Equal(nodeTestClock.UtcNow + TimeSpan.FromMinutes(20), nodeSession.NextAttemptAt);

                nodeTestClock.UtcNow = nodeSession.NextAttemptAt!.Value;
                stubNodeServer.RetryAfter = null;
                nodeSession.IsJobHeld = false;
                await nodeSession.GetTokenAsync();
                Assert.InRange((nodeSession.NextAttemptAt!.Value - nodeTestClock.UtcNow).TotalSeconds, Timing.LongestRetry.TotalSeconds * 0.8, Timing.LongestRetry.TotalSeconds);
            });
        }

        /// <summary>
        /// While a job is held a refusal is asked again after 1 and 2 s, and still only the third one in a row counts as a removal. A key Windows cannot open keeps the longer pauses, because it may come back.
        /// </summary>
        /// <param name="isKeyMissing">Whether Windows cannot open the key.</param>
        /// <param name="first">The first pause in seconds.</param>
        /// <param name="second">The second pause in seconds.</param>
        [Theory]
        [InlineData(false, 1, 2)]
        [InlineData(true, 5, 10)]
        public async Task NodeHeldJob_RefusalsAreConfirmedQuickly(bool isKeyMissing, int first, int second)
        {
            await StubSessionAsync(async (nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                nodeSession.IsJobHeld = true;
                stubNodeServer.Status = 401;
                if (isKeyMissing)
                {
                    NodeIdentity nodeIdentity = Create.NodeIdentity(identityPath)!;
                    Assert.True(new NodeIdentity(nodeIdentity.NodeId, "missing", nodeIdentity.KeyKind, null, nodeIdentity.KeyCreatedAt).Write(identityPath));
                }

                foreach (int seconds in new int[] { first, second })
                {
                    Assert.Null(await nodeSession.GetTokenAsync());
                    Assert.NotEqual(NodeSessionState.Refused, nodeSession.State);
                    Assert.Equal(nodeTestClock.UtcNow + TimeSpan.FromSeconds(seconds), nodeSession.NextAttemptAt);
                    nodeTestClock.UtcNow = nodeSession.NextAttemptAt!.Value;
                }

                Assert.Null(await nodeSession.GetTokenAsync());
                Assert.Equal((NodeSessionState.Refused, isKeyMissing), (nodeSession.State, nodeSession.IsKeyUnavailable));
            });
        }

        /// <summary>
        /// A timer that ends the wait a little early does not cost another second: the next attempt is made. A real rest of the wait is kept (DiGi.Node#12).
        /// </summary>
        [Fact]
        public async Task NodeHeldJob_EarlyTimerAsksAgain()
        {
            await StubSessionAsync(async (nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                nodeSession.IsJobHeld = true;
                stubNodeServer.Status = 401;
                Assert.Null(await nodeSession.GetTokenAsync());

                DateTimeOffset nextAttemptAt = nodeSession.NextAttemptAt!.Value;
                nodeTestClock.UtcNow = nextAttemptAt - TimeSpan.FromMilliseconds(51);
                Assert.Null(await nodeSession.GetTokenAsync());
                Assert.Equal(nextAttemptAt, nodeSession.NextAttemptAt);

                nodeTestClock.UtcNow = nextAttemptAt - TimeSpan.FromMilliseconds(20);
                Assert.Null(await nodeSession.GetTokenAsync());
                Assert.Equal(nodeTestClock.UtcNow + TimeSpan.FromSeconds(2), nodeSession.NextAttemptAt);
            });
        }

        /// <summary>
        /// While a job is held the heartbeat too is repeated after 1 s, doubled up to 60 s.
        /// </summary>
        [Fact]
        public async Task NodeHeldJob_HeartbeatRetriesQuickly()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.NodeSession.IsJobHeld = true;
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            foreach (double seconds in new double[] { 1, 2, 4, 8, 16, 32, 60, 60 })
            {
                heartbeatCall.Refuse(500);
                DelayCall delayCall = await heartbeatHarness.PauseAsync();
                Assert.InRange(delayCall.Delay.TotalSeconds, seconds * 0.8, seconds);
                heartbeatHarness.End(delayCall);
                heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            }
        }
    }
}
