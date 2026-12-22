using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies against the real routes that a session is opened, reused for under 12 minutes, renewed at 12 and at once after Invalidate.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSession_ReusesAndRenewsTheSession()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            await nodeServerFixture.PairAsync();

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
            int changes = 0;
            nodeSession.StateChanged += (sender, eventArgs) => changes++;
            Assert.Equal(NodeSessionState.Offline, nodeSession.State);

            string? token = await nodeSession.GetTokenAsync();
            Assert.NotNull(token);
            Assert.Equal(NodeSessionState.Connected, nodeSession.State);
            Assert.Equal(["node/session/challenge", "node/session"], nodeFaultHandler.Routes);
            Assert.Equal(1L, await nodeServerFixture.ScalarAsync($"SELECT count(*) FROM node.node_session WHERE token_hash = '{DiGi.Node.WebAPI.Query.SessionTokenHash(token)}'"));

            nodeServerFixture.Clock.UtcNow += Timing.SessionRenewal - TimeSpan.FromSeconds(1);
            Assert.Equal(token, await nodeSession.GetTokenAsync());
            Assert.Equal(2, nodeFaultHandler.Routes.Count);

            nodeServerFixture.Clock.UtcNow += TimeSpan.FromSeconds(1);
            string? token_Renewed = await nodeSession.GetTokenAsync();
            Assert.NotNull(token_Renewed);
            Assert.NotEqual(token, token_Renewed);
            Assert.Equal(4, nodeFaultHandler.Routes.Count);

            nodeSession.Invalidate();
            string? token_Invalidated = await nodeSession.GetTokenAsync();
            Assert.NotNull(token_Invalidated);
            Assert.NotEqual(token_Renewed, token_Invalidated);
            Assert.Equal(6, nodeFaultHandler.Routes.Count);
            Assert.Equal(1, changes);
        }

        /// <summary>
        /// Verifies against the real routes that a removed machine counts as refused only after three refusals with growing pauses, that its keys and identity stay, and that the same session serves a new pairing at once.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSession_RemovedMachineIsRefusedAfterThreeRefusals()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            NodePairingFlowResult nodePairingFlowResult = await nodeServerFixture.PairAsync();

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
            Assert.NotNull(await nodeSession.GetTokenAsync());

            string text = File.ReadAllText(nodeServerFixture.IdentityPath);
            List<string> names = nodeServerFixture.KeyStore.Names;
            await nodeServerFixture.RemoveMachineAsync(nodePairingFlowResult.NodeId!.Value);

            nodeSession.Invalidate();
            Assert.Null(await nodeSession.GetTokenAsync());
            Assert.NotEqual(NodeSessionState.Refused, nodeSession.State);
            Assert.Equal(4, nodeFaultHandler.Routes.Count);

            // No request while the pause runs.
            Assert.Null(await nodeSession.GetTokenAsync());
            Assert.Equal(4, nodeFaultHandler.Routes.Count);

            nodeServerFixture.Clock.UtcNow += TimeSpan.FromSeconds(5);
            Assert.Null(await nodeSession.GetTokenAsync());
            Assert.NotEqual(NodeSessionState.Refused, nodeSession.State);
            Assert.Equal(6, nodeFaultHandler.Routes.Count);

            nodeServerFixture.Clock.UtcNow += TimeSpan.FromSeconds(10);
            Assert.Null(await nodeSession.GetTokenAsync());
            Assert.Equal(NodeSessionState.Refused, nodeSession.State);
            Assert.False(nodeSession.IsKeyUnavailable);
            Assert.Equal(8, nodeFaultHandler.Routes.Count);
            Assert.Equal(nodeServerFixture.Clock.UtcNow + Timing.RefusedRetry, nodeSession.NextAttemptAt);

            nodeSession.Invalidate();
            Assert.Null(await nodeSession.GetTokenAsync());
            Assert.False(await nodeSession.RotateKeyAsync());
            Assert.Equal(8, nodeFaultHandler.Routes.Count);

            nodeServerFixture.Clock.UtcNow += Timing.RefusedRetry;
            Assert.Null(await nodeSession.GetTokenAsync());
            Assert.Equal(10, nodeFaultHandler.Routes.Count);
            Assert.Equal(NodeSessionState.Refused, nodeSession.State);

            Assert.Equal(names, nodeServerFixture.KeyStore.Names);
            Assert.Equal(text, File.ReadAllText(nodeServerFixture.IdentityPath));

            await nodeServerFixture.PairAsync();
            Assert.NotNull(await nodeSession.GetTokenAsync());
            Assert.Equal(NodeSessionState.Connected, nodeSession.State);
        }

        /// <summary>
        /// Verifies the pauses of an unreachable server: doubled from five seconds and shortened by at most a fifth, a longer Retry-After followed up to an hour, and the old token answered only while it is valid.
        /// </summary>
        [Fact]
        public async Task NodeSession_OfflineBackoffAndRetryAfter()
        {
            await StubSessionAsync(async (nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                string? token = await nodeSession.GetTokenAsync();
                Assert.NotNull(token);

                stubNodeServer.Status = 503;
                nodeTestClock.UtcNow += Timing.SessionRenewal;

                foreach (double seconds in new double[] { 5, 10, 20, 40 })
                {
                    Assert.Equal(token, await nodeSession.GetTokenAsync());
                    Assert.Equal(NodeSessionState.Offline, nodeSession.State);
                    Assert.InRange((nodeSession.NextAttemptAt!.Value - nodeTestClock.UtcNow).TotalSeconds, seconds * 0.8, seconds);
                    nodeTestClock.UtcNow = nodeSession.NextAttemptAt!.Value;
                }

                stubNodeServer.RetryAfter = TimeSpan.FromMinutes(20);
                await nodeSession.GetTokenAsync();
                Assert.Equal(nodeTestClock.UtcNow + TimeSpan.FromMinutes(20), nodeSession.NextAttemptAt);

                nodeTestClock.UtcNow = nodeSession.NextAttemptAt!.Value;
                stubNodeServer.RetryAfter = TimeSpan.FromHours(5);

                // The token of one hour has ended by now.
                nodeTestClock.UtcNow += TimeSpan.FromHours(1);
                Assert.Null(await nodeSession.GetTokenAsync());
                Assert.Equal(nodeTestClock.UtcNow + Timing.LongestRetryAfter, nodeSession.NextAttemptAt);

                stubNodeServer.Status = 200;
                nodeTestClock.UtcNow = nodeSession.NextAttemptAt!.Value;
                Assert.NotNull(await nodeSession.GetTokenAsync());
                Assert.Equal(NodeSessionState.Connected, nodeSession.State);
                Assert.Null(nodeSession.NextAttemptAt);
            });
        }

        /// <summary>
        /// Verifies that a 426 answer shows the required version and waits five minutes, and that a later session clears it.
        /// </summary>
        [Fact]
        public async Task NodeSession_UpdateRequired()
        {
            await StubSessionAsync(async (nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                stubNodeServer.Status = 426;
                Assert.Null(await nodeSession.GetTokenAsync());
                Assert.Equal(NodeSessionState.UpdateRequired, nodeSession.State);
                Assert.Equal("9.9.9", nodeSession.MinimumVersion);
                Assert.Equal(nodeTestClock.UtcNow + Timing.LongestRetry, nodeSession.NextAttemptAt);

                stubNodeServer.Status = 200;
                nodeTestClock.UtcNow += Timing.LongestRetry;
                Assert.NotNull(await nodeSession.GetTokenAsync());
                Assert.Null(nodeSession.MinimumVersion);
                Assert.Equal(NodeSessionState.Connected, nodeSession.State);
            });
        }

        /// <summary>
        /// Verifies that a clock set backwards does not freeze the session: a token with a negative age is renewed, and a pause longer than an hour is over while a shorter one still runs.
        /// </summary>
        [Fact]
        public async Task NodeSession_ClockSetBack()
        {
            await StubSessionAsync(async (nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                string? token = await nodeSession.GetTokenAsync();
                nodeTestClock.UtcNow -= TimeSpan.FromSeconds(1);
                string? token_Renewed = await nodeSession.GetTokenAsync();
                Assert.NotNull(token_Renewed);
                Assert.NotEqual(token, token_Renewed);

                stubNodeServer.Status = 503;
                stubNodeServer.RetryAfter = Timing.LongestRetryAfter;
                nodeSession.Invalidate();
                Assert.Null(await nodeSession.GetTokenAsync());
                Assert.Equal(5, stubNodeHandler.Routes.Count);

                DateTimeOffset nextAttemptAt = nodeSession.NextAttemptAt!.Value;

                // Exactly the longest pause away: it still runs.
                nodeTestClock.UtcNow = nextAttemptAt - Timing.LongestRetryAfter;
                Assert.Null(await nodeSession.GetTokenAsync());
                Assert.Equal(5, stubNodeHandler.Routes.Count);

                nodeTestClock.UtcNow = nextAttemptAt - Timing.LongestRetryAfter - TimeSpan.FromSeconds(1);
                Assert.Null(await nodeSession.GetTokenAsync());
                Assert.Equal(6, stubNodeHandler.Routes.Count);
            });
        }

        /// <summary>
        /// Verifies when a key is due for rotation: 29 days old, of unknown age, with an unfinished rotation or created more than a day in the future; never for a machine that is not paired.
        /// </summary>
        [Fact]
        public async Task NodeSession_IsKeyRotationDue()
        {
            await StubSessionAsync((nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                DateTimeOffset now = nodeTestClock.UtcNow;

                bool Due(Guid? nodeId, string? pendingKeyName, DateTimeOffset? keyCreatedAt)
                {
                    Assert.True(new NodeIdentity(nodeId, "stub.key", NodeKeyKind.Software, pendingKeyName, keyCreatedAt).Write(identityPath));
                    return nodeSession.IsKeyRotationDue;
                }

                Guid guid = Guid.NewGuid();
                Assert.False(Due(guid, null, now - Timing.KeyRotationDue + TimeSpan.FromSeconds(1)));
                Assert.True(Due(guid, null, now - Timing.KeyRotationDue));
                Assert.True(Due(guid, null, null));
                Assert.True(Due(guid, "pending", now));
                Assert.False(Due(guid, null, now + TimeSpan.FromDays(1)));
                Assert.True(Due(guid, null, now + TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1)));
                Assert.False(Due(null, "pending", null));
                Assert.Equal(TimeSpan.FromDays(29), Timing.KeyRotationDue);

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// Verifies that the loop tries a failed rotation again after five minutes, then after ten, and that a clock set back by hours ends the wait while one set back by minutes does not.
        /// </summary>
        [Fact]
        public async Task NodeConnectionLoop_RotationBackoffAndClockSetBack()
        {
            await StubSessionAsync(async (nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                Assert.True(new NodeIdentity(Guid.NewGuid(), "stub.key", NodeKeyKind.Software, null, null).Write(identityPath));

                using CancellationTokenSource cancellationTokenSource = new();
                List<int> rotations = [];
                int round = 0;
                NodeConnectionLoop nodeConnectionLoop = new(nodeSession, nodeTestClock, (delay, cancellationToken) =>
                {
                    round++;
                    rotations.Add(stubNodeHandler.Routes.Count(x => x == "node/key/rotate"));
                    nodeTestClock.UtcNow += delay;

                    // After round 16 the second wait of ten minutes is running.
                    if (round == 7)
                    {
                        nodeTestClock.UtcNow -= TimeSpan.FromMinutes(30);
                    }
                    else if (round == 8)
                    {
                        nodeTestClock.UtcNow -= TimeSpan.FromHours(2);
                    }
                    else if (round == 9)
                    {
                        cancellationTokenSource.Cancel();
                    }

                    return Task.CompletedTask;
                });

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nodeConnectionLoop.RunAsync(cancellationTokenSource.Token));

                // Rounds 1 to 5 one try, round 6 (five minutes on) the second, round 8 (half an hour back) none, round 9 (hours back) the third.
                Assert.Equal([1, 1, 1, 1, 1, 2, 2, 2, 3], rotations);
            });
        }

        /// <summary>
        /// Verifies that the loop comes back when the pause of the session ends, waits a minute when connected, survives a failing round and ends only with the cancellation.
        /// </summary>
        [Fact]
        public async Task NodeConnectionLoop_DelaysAndCancellation()
        {
            await StubSessionAsync(async (nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath) =>
            {
                using CancellationTokenSource cancellationTokenSource = new();
                List<TimeSpan> delays = [];
                stubNodeServer.Status = 503;

                // A round that throws: the subscriber of the state fails on both changes.
                int changes = 0;
                nodeSession.StateChanged += (sender, eventArgs) =>
                {
                    changes++;
                    throw new InvalidOperationException("A round failed.");
                };

                NodeConnectionLoop nodeConnectionLoop = new(nodeSession, nodeTestClock, (delay, cancellationToken) =>
                {
                    delays.Add(delay);
                    nodeTestClock.UtcNow += delay;
                    stubNodeServer.Status = 200;

                    if (delays.Count == 3)
                    {
                        cancellationTokenSource.Cancel();
                    }

                    return Task.CompletedTask;
                });

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nodeConnectionLoop.RunAsync(cancellationTokenSource.Token));

                Assert.Equal(2, changes);
                Assert.Equal(3, delays.Count);
                Assert.InRange(delays[0].TotalSeconds, 4, 5);
                Assert.Equal(Timing.Loop, delays[1]);
                Assert.Equal(Timing.Loop, delays[2]);
            });
        }

        // A paired machine against a stub server: one key, a fresh identity and a clock the fact moves.
        private static async Task StubSessionAsync(Func<NodeSession, StubNodeServer, StubNodeHandler, NodeTestClock, string, Task> func)
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string identityPath = Path.Combine(directoryPath, "identity.json");

                NodeTestClock nodeTestClock = new();
                MemoryNodeKeyStore memoryNodeKeyStore = new();
                memoryNodeKeyStore.Create("stub.key");
                Assert.True(new NodeIdentity(Guid.NewGuid(), "stub.key", NodeKeyKind.Software, null, nodeTestClock.UtcNow).Write(identityPath));

                StubNodeServer stubNodeServer = new();
                StubNodeHandler stubNodeHandler = new(stubNodeServer.Answer);
                using NodeSession nodeSession = new(memoryNodeKeyStore, ClientOf(stubNodeHandler), identityPath, nodeTestClock);

                await func(nodeSession, stubNodeServer, stubNodeHandler, nodeTestClock, identityPath);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }
}
