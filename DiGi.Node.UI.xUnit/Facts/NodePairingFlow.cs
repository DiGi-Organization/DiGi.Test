using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies a pairing from the start to the approval against the real routes: identity.json names the new key before the server is asked while it keeps the earlier machine and keys, names the new machine after the approval, and the keys of the earlier pairing are deleted only then.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingFlow_PairsFromStartToApproval()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);

            MemoryNodeKeyStore memoryNodeKeyStore = nodeServerFixture.KeyStore;
            memoryNodeKeyStore.Create("earlier.current");
            memoryNodeKeyStore.Create("earlier.pending");
            Guid nodeId_Earlier = Guid.NewGuid();
            Assert.True(new NodeIdentity(nodeId_Earlier, "earlier.current", NodeKeyKind.Software, "earlier.pending", nodeServerFixture.Clock.UtcNow).Write(nodeServerFixture.IdentityPath));

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();

            // What is on the disk at the moment the request leaves.
            NodeIdentity? nodeIdentity_AtRequest = null;
            List<string> names_AtRequest = [];
            nodeFaultHandler.Override = (httpRequestMessage, route) =>
            {
                if (route == "node/pairings")
                {
                    nodeIdentity_AtRequest = DiGi.Node.UI.Create.NodeIdentity(nodeServerFixture.IdentityPath);
                    names_AtRequest = memoryNodeKeyStore.Names;
                }

                return null;
            };

            NodePairingResult? nodePairingResult = null;
            bool approved = false;
            DateTimeOffset keyCreatedAt = nodeServerFixture.Clock.UtcNow;
            NodePairingFlow nodePairingFlow = new(memoryNodeKeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock, async (delay, cancellationToken) =>
            {
                nodeServerFixture.Clock.UtcNow += delay;

                // The first poll finds the pairing not approved yet.
                if (nodeFaultHandler.Routes.Contains("node/pairings/token") && !approved)
                {
                    approved = true;
                    await nodeServerFixture.ApproveAsync(nodePairingResult!.UserCode);
                }
            });

            NodePairingFlowResult nodePairingFlowResult = await nodePairingFlow.PairAsync(nodeServerFixture.MachineName, x => nodePairingResult = x);

            Assert.Equal(NodePairingStatus.Paired, nodePairingFlowResult.Status);
            Assert.Null(nodePairingFlowResult.Message);
            Assert.Equal(["node/pairings", "node/pairings/token", "node/pairings/token"], nodeFaultHandler.Routes);

            NodeIdentity nodeIdentity = ReadNodeIdentity(nodeServerFixture.IdentityPath);
            Assert.NotNull(nodeIdentity_AtRequest);
            Assert.Equal(nodeId_Earlier, nodeIdentity_AtRequest.NodeId);
            Assert.Equal("earlier.current", nodeIdentity_AtRequest.KeyName);
            Assert.Equal("earlier.pending", nodeIdentity_AtRequest.PendingKeyName);
            Assert.Equal(nodeIdentity.KeyName, nodeIdentity_AtRequest.PairingKeyName);
            Assert.Contains(nodeIdentity.KeyName!, names_AtRequest);
            Assert.Contains("earlier.current", names_AtRequest);
            Assert.Contains("earlier.pending", names_AtRequest);
            Assert.Null(nodeIdentity.PairingKeyName);
            Assert.StartsWith("DiGi.Node-", nodeIdentity.KeyName);

            Assert.Equal(nodePairingFlowResult.NodeId, nodeIdentity.NodeId);
            Assert.Null(nodeIdentity.PendingKeyName);
            Assert.Equal(NodeKeyKind.Software, nodeIdentity.KeyKind);
            Assert.Equal(keyCreatedAt, nodeIdentity.KeyCreatedAt);
            Assert.Equal([nodeIdentity.KeyName!], memoryNodeKeyStore.Names);
            Assert.Equal(memoryNodeKeyStore.PublicKey(nodeIdentity.KeyName), (await nodeServerFixture.ServerKeysAsync(nodeIdentity.NodeId)).PublicKey);

            // The address the browser is sent to passes the check of the tray.
            Uri? uri = DiGi.Node.UI.Query.PairingUri(nodePairingResult!.VerificationUri, nodePairingResult.UserCode);
            Assert.NotNull(uri);
            Assert.EndsWith("code=" + nodePairingResult.UserCode, uri.Query);
        }

        /// <summary>
        /// Verifies that a pairing that expires, is refused, cannot start or is cancelled leaves identity.json byte for byte as it was (also a damaged one, also none), keeps the earlier keys, deletes the key it created and registers no machine.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingFlow_UnfinishedPairingKeepsTheEarlierIdentity()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);

            MemoryNodeKeyStore memoryNodeKeyStore = nodeServerFixture.KeyStore;
            memoryNodeKeyStore.Create("earlier.current");

            string identityPath = nodeServerFixture.IdentityPath;
            Assert.True(new NodeIdentity(Guid.NewGuid(), "earlier.current", NodeKeyKind.Software, null, nodeServerFixture.Clock.UtcNow).Write(identityPath));

            string?[] texts = [File.ReadAllText(identityPath), "{ damaged", null];
            string[] endings = ["expired", "refused", "start refused", "offline at start", "cancelled"];

            foreach (string? text in texts)
            {
                foreach (string ending in endings)
                {
                    if (text is null)
                    {
                        File.Delete(identityPath);
                    }
                    else
                    {
                        File.WriteAllText(identityPath, text);
                    }

                    (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
                    nodeFaultHandler.Override = (httpRequestMessage, route) => ending switch
                    {
                        "refused" when route == "node/pairings/token" => JsonAnswer(400, new NodeErrorResult("access_denied", "Denied.")),
                        "start refused" => JsonAnswer(429, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.RateLimited, "Too many.")),
                        _ => null
                    };

                    if (ending == "offline at start")
                    {
                        nodeFaultHandler.Fail(0, false);
                    }

                    using CancellationTokenSource cancellationTokenSource = new();
                    NodePairingFlow nodePairingFlow = new(memoryNodeKeyStore, nodeWebAPIClient, identityPath, nodeServerFixture.Clock, (delay, cancellationToken) =>
                    {
                        if (ending == "cancelled")
                        {
                            cancellationTokenSource.Cancel();
                        }
                        else
                        {
                            // A minute a poll, so that the code ends after a few of them.
                            nodeServerFixture.Clock.UtcNow += delay > TimeSpan.FromMinutes(1) ? delay : TimeSpan.FromMinutes(1);
                        }

                        return Task.CompletedTask;
                    });

                    if (ending == "cancelled")
                    {
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => nodePairingFlow.PairAsync(nodeServerFixture.MachineName, null, cancellationTokenSource.Token));
                    }
                    else
                    {
                        NodePairingFlowResult nodePairingFlowResult = await nodePairingFlow.PairAsync(nodeServerFixture.MachineName);
                        Assert.Equal(ending == "expired" ? NodePairingStatus.Expired : NodePairingStatus.Failed, nodePairingFlowResult.Status);
                        Assert.Null(nodePairingFlowResult.NodeId);
                        Assert.False(string.IsNullOrWhiteSpace(nodePairingFlowResult.Message));
                    }

                    Assert.Equal(text, File.Exists(identityPath) ? File.ReadAllText(identityPath) : null);
                    Assert.Equal(["earlier.current"], memoryNodeKeyStore.Names);

                    // The pairing starts of one address are limited: an hour passes between two cases.
                    nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(61);
                }
            }

            Assert.Equal(0L, await nodeServerFixture.ScalarAsync($"SELECT count(*) FROM node.node WHERE user_id = {nodeServerFixture.User.UserId}"));
        }

        /// <summary>
        /// Verifies against the real routes that an approval given just before the end of the code is collected: when the last answer before the end is lost, on the way there or on the way back, and when the poll on the end of the code comes too soon and is told to slow down.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingFlow_ApprovalJustBeforeTheEndIsCollected()
        {
            foreach (string ending in new[] { "request lost", "answer lost", "slow down" })
            {
                await ApprovalJustBeforeTheEndAsync(ending);
            }
        }

        // One pairing approved just before the end of its code; ending says what goes wrong with the poll on the end.
        private static async Task ApprovalJustBeforeTheEndAsync(string ending)
        {
            // The server stamps the first answer with the clock of the database and checks the approval against the system
            // clock: the code is started so that it ends one minute from now.
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync(new NodeTestClock(DateTimeOffset.UtcNow - DiGi.Node.Constants.Duration.PairingCode + TimeSpan.FromMinutes(1)));
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);

            NodeTestClock nodeTestClock = nodeServerFixture.Clock;
            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();

            NodePairingResult? nodePairingResult = null;
            DateTimeOffset expiresAt = default;
            int delays = 0;
            NodePairingFlow nodePairingFlow = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeTestClock, async (delay, cancellationToken) =>
            {
                delays++;
                if (delays == 1)
                {
                    // Straight to the last polls of the code.
                    nodeTestClock.UtcNow = expiresAt - TimeSpan.FromSeconds(ending == "slow down" ? 3 : 5);
                    return;
                }

                if (delays == 2)
                {
                    await nodeServerFixture.ApproveAsync(nodePairingResult!.UserCode);
                    if (ending != "slow down")
                    {
                        nodeFaultHandler.Fail(0, ending == "answer lost");
                    }
                }

                nodeTestClock.UtcNow += delay;
            });

            NodePairingFlowResult nodePairingFlowResult = await nodePairingFlow.PairAsync(nodeServerFixture.MachineName, x =>
            {
                nodePairingResult = x;
                expiresAt = nodeTestClock.UtcNow + TimeSpan.FromSeconds(x.ExpiresIn);
            });

            Assert.Equal(NodePairingStatus.Paired, nodePairingFlowResult.Status);
            Assert.Equal(ending != "slow down", nodeFaultHandler.Faulted);
            Assert.True(nodeTestClock.UtcNow > expiresAt);
            Assert.Equal(nodePairingFlowResult.NodeId, ReadNodeIdentity(nodeServerFixture.IdentityPath).NodeId);
            Assert.Single(nodeServerFixture.KeyStore.Names);
        }

        /// <summary>
        /// Verifies the polls of an unapproved pairing: one every interval, the last exactly on the end of the code, and no poll after its authorization_pending.
        /// </summary>
        [Fact]
        public async Task NodePairingFlow_PendingEndsOnTheEndOfTheCode()
        {
            (NodePairingFlowResult nodePairingFlowResult, List<double> polls) = await StubPairingAsync(x => PendingAnswer());

            Assert.Equal(NodePairingStatus.Expired, nodePairingFlowResult.Status);
            Assert.Equal(Enumerable.Range(1, 120).Select(x => x * 5.0), polls);
        }

        /// <summary>
        /// Verifies that network errors, 5xx and 429 answers around the end of the code are asked for again until the end of the code plus the two minutes of the repeated answer, and not longer, while authorization_pending after the end ends at once.
        /// </summary>
        /// <param name="ending">The answer of every poll, or of every poll up to the end of the code.</param>
        [Theory]
        [InlineData("network")]
        [InlineData("503")]
        [InlineData("429")]
        [InlineData("503 then pending")]
        public async Task NodePairingFlow_NoAnswerAroundTheEndIsRetried(string ending)
        {
            (NodePairingFlowResult nodePairingFlowResult, List<double> polls) = await StubPairingAsync(x => ending switch
            {
                "network" => throw new HttpRequestException("No network."),
                "429" => JsonAnswer(429, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.RateLimited, "Too many."), TimeSpan.FromSeconds(45)),
                "503" => JsonAnswer(503, new NodeErrorResult(null, "No.")),
                _ => x <= 600 ? JsonAnswer(503, new NodeErrorResult(null, "No.")) : PendingAnswer()
            });

            Assert.Equal(NodePairingStatus.Expired, nodePairingFlowResult.Status);
            Assert.Contains(600.0, polls);

            if (ending == "503 then pending")
            {
                Assert.Single(polls, x => x > 600);
                Assert.True(polls[^1] <= 630);
                return;
            }

            Assert.Equal(720.0, polls[^1]);
            Assert.Contains(polls, x => x > 600 && x < 720);
        }

        private static HttpResponseMessage PendingAnswer()
        {
            return JsonAnswer(400, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.AuthorizationPending, "Not yet."));
        }

        // A pairing against a stub: the code lasts 600 s, polled every 5 s. Answers the seconds of every poll.
        private static async Task<(NodePairingFlowResult NodePairingFlowResult, List<double> Polls)> StubPairingAsync(Func<double, HttpResponseMessage> func)
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                NodeTestClock nodeTestClock = new();
                DateTimeOffset dateTimeOffset = nodeTestClock.UtcNow;
                List<double> polls = [];
                StubNodeHandler stubNodeHandler = new((httpRequestMessage, route) =>
                {
                    if (route == "node/pairings")
                    {
                        return JsonAnswer(200, new NodePairingResult("device", "ABCD-2345", DiGi.Node.Constants.Default.PairingVerificationUri, 600, 5));
                    }

                    double seconds = (nodeTestClock.UtcNow - dateTimeOffset).TotalSeconds;
                    polls.Add(seconds);
                    Assert.True(polls.Count < 500, "The pairing does not end.");
                    return func(seconds);
                });

                MemoryNodeKeyStore memoryNodeKeyStore = new();
                NodePairingFlow nodePairingFlow = new(memoryNodeKeyStore, ClientOf(stubNodeHandler), Path.Combine(directoryPath, "identity.json"), nodeTestClock, (delay, cancellationToken) =>
                {
                    nodeTestClock.UtcNow += delay;
                    return Task.CompletedTask;
                });

                NodePairingFlowResult nodePairingFlowResult = await nodePairingFlow.PairAsync("Laptop");
                Assert.Empty(memoryNodeKeyStore.Names);

                return (nodePairingFlowResult, polls);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }
}
