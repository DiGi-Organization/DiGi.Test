using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The key of a pairing that never finished is deleted at the next pairing, whether that one fails or succeeds; the key of the earlier pairing stays until an approval.
        /// </summary>
        [Fact]
        public async Task NodeRepairing_UnfinishedPairingKeyIsDeletedAtTheNext()
        {
            foreach (bool approved in new[] { false, true })
            {
                string directoryPath = NewNodeDirectory();
                try
                {
                    string identityPath = Path.Combine(directoryPath, "identity.json");
                    MemoryNodeKeyStore memoryNodeKeyStore = new();
                    memoryNodeKeyStore.Create("earlier.key");
                    memoryNodeKeyStore.Create("unfinished.key");
                    Guid nodeId = Guid.NewGuid();
                    Assert.True(new NodeIdentity(nodeId, "earlier.key", NodeKeyKind.Software, null, DateTimeOffset.UtcNow, "unfinished.key").Write(identityPath));

                    NodePairingFlowResult nodePairingFlowResult = await PairOnStubAsync(memoryNodeKeyStore, identityPath, approved ? nodeId : null);

                    Assert.Equal(approved ? NodePairingStatus.Paired : NodePairingStatus.Failed, nodePairingFlowResult.Status);
                    Assert.Contains("unfinished.key", memoryNodeKeyStore.Deleted);
                    Assert.Equal(approved, !memoryNodeKeyStore.Names.Contains("earlier.key"));
                    Assert.Single(memoryNodeKeyStore.Names);
                    Assert.Equal(nodeId, ReadNodeIdentity(identityPath).NodeId);
                    Assert.Equal(approved, ReadNodeIdentity(identityPath).PairingKeyName is null);
                }
                finally
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }

        /// <summary>
        /// After a pairing as another machine the waiting transitions are set aside with the refused ones and the held jobs are given up; a pairing as the same machine and a pairing that fails keep both.
        /// </summary>
        /// <param name="ending">How the pairing ends.</param>
        [Theory]
        [InlineData("another machine")]
        [InlineData("same machine")]
        [InlineData("failed")]
        public async Task NodeRepairing_AnotherMachineDiscardsTheJobData(string ending)
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string identityPath = Path.Combine(directoryPath, "identity.json");
                MemoryNodeKeyStore memoryNodeKeyStore = new();
                memoryNodeKeyStore.Create("earlier.key");
                Guid nodeId = Guid.NewGuid();
                Assert.True(new NodeIdentity(nodeId, "earlier.key", NodeKeyKind.Software, null, DateTimeOffset.UtcNow).Write(identityPath));
                (Guid jobId_Held, Guid jobId_Ended) = SeedJobData(directoryPath);

                await PairOnStubAsync(memoryNodeKeyStore, identityPath, ending switch { "another machine" => Guid.NewGuid(), "same machine" => nodeId, _ => null });

                NodeJobStore nodeJobStore = new(directoryPath);
                NodeOutboxStore nodeOutboxStore = new(directoryPath);
                if (ending == "another machine")
                {
                    Assert.Empty(nodeJobStore.Entries());
                    Assert.False(Directory.Exists(nodeJobStore.JobDirectory(jobId_Held)));
                    Assert.Empty(nodeOutboxStore.Entries());
                    Assert.True(File.Exists(Path.Combine(directoryPath, "outbox", "rejected", jobId_Ended.ToString("D") + ".json")));
                }
                else
                {
                    Assert.Equal(jobId_Held, Assert.Single(nodeJobStore.Entries()).JobId);
                    Assert.True(Directory.Exists(nodeJobStore.JobDirectory(jobId_Held)));
                    Assert.Equal(jobId_Ended, Assert.Single(nodeOutboxStore.Entries()).JobId);
                }
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// A computer that wakes after the end of the code with the network not up yet asks for two minutes more, once: an approval given meanwhile is collected, and without an answer the pairing ends.
        /// </summary>
        /// <param name="isNetworkBack">Whether the network comes back within the two minutes.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task NodeRepairing_WakeAfterTheEndIsAskedAgainOnce(bool isNetworkBack)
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

                    polls.Add((nodeTestClock.UtcNow - dateTimeOffset).TotalSeconds);
                    Assert.True(polls.Count < 100, "The pairing does not end.");

                    return isNetworkBack && polls.Count > 2 ? JsonAnswer(200, new NodeIdResult(Guid.NewGuid())) : throw new HttpRequestException("No network.");
                });

                bool slept = false;
                NodePairingFlow nodePairingFlow = new(new MemoryNodeKeyStore(), ClientOf(stubNodeHandler), Path.Combine(directoryPath, "identity.json"), nodeTestClock, (delay, cancellationToken) =>
                {
                    // The first wait is a sleep of 20 minutes.
                    nodeTestClock.UtcNow += slept ? delay : TimeSpan.FromMinutes(20);
                    slept = true;

                    return Task.CompletedTask;
                });

                NodePairingFlowResult nodePairingFlowResult = await nodePairingFlow.PairAsync("Laptop");

                Assert.Equal(1200.0, polls[0]);
                if (isNetworkBack)
                {
                    Assert.Equal(NodePairingStatus.Paired, nodePairingFlowResult.Status);
                    Assert.Equal(3, polls.Count);
                }
                else
                {
                    Assert.Equal(NodePairingStatus.Expired, nodePairingFlowResult.Status);
                    Assert.Equal(1320.0, polls[^1]);
                }
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        // A pairing against a stub that approves at the first poll as the machine given, or refuses to start when it is null.
        private static async Task<NodePairingFlowResult> PairOnStubAsync(MemoryNodeKeyStore memoryNodeKeyStore, string identityPath, Guid? nodeId)
        {
            StubNodeHandler stubNodeHandler = new((httpRequestMessage, route) =>
            {
                if (nodeId is not Guid guid)
                {
                    return JsonAnswer(429, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.RateLimited, "Too many."));
                }

                return route == "node/pairings"
                    ? JsonAnswer(200, new NodePairingResult("device", "ABCD-2345", DiGi.Node.Constants.Default.PairingVerificationUri, 600, 5))
                    : JsonAnswer(200, new NodeIdResult(guid));
            });

            NodePairingFlow nodePairingFlow = new(memoryNodeKeyStore, ClientOf(stubNodeHandler), identityPath, delayAsync: (delay, cancellationToken) => Task.CompletedTask);

            return await nodePairingFlow.PairAsync("Laptop");
        }

        // One held job with its folder, and one ended job whose result waits to be sent.
        private static (Guid Held, Guid Ended) SeedJobData(string directoryPath)
        {
            Guid jobId_Held = Guid.NewGuid();
            Guid jobId_Ended = Guid.NewGuid();

            NodeJobStore nodeJobStore = new(directoryPath);
            Assert.True(nodeJobStore.Write(new NodeJournalEntry(jobId_Held, Guid.NewGuid(), "aa", nodeJobStore.JobDirectory(jobId_Held), DateTimeOffset.UtcNow, 120, 86400)));
            Assert.True(new NodeOutboxStore(directoryPath).Write(new NodeOutboxEntry(jobId_Ended, Guid.NewGuid(), NodeOutboxKind.Complete, NodeJobReason.Undefined, "{}", null, null, null, DateTimeOffset.UtcNow)));

            return (jobId_Held, jobId_Ended);
        }
    }
}
