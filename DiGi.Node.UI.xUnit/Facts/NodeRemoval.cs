using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// "Remove this machine" against the real routes: the server revokes the machine, and the identity, every key and the job data leave this computer. It works with the key of an unconfirmed rotation, and on a machine the owner removed on the web.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeRemoval_RevokesAndDeletesEverything()
        {
            foreach (string start in new[] { "paired", "rotation not confirmed", "removed on the web" })
            {
                await RemovalAsync(start);
            }
        }

        // One paired machine removed against the real routes; start says what is special about it before.
        private static async Task RemovalAsync(string start)
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);

            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;
            NodeIdentity nodeIdentity = ReadNodeIdentity(nodeServerFixture.IdentityPath);
            SeedJobData(nodeServerFixture.DirectoryPath);

            if (start == "rotation not confirmed")
            {
                // The server never learned of the new key: the current one is the key named as pending.
                nodeServerFixture.KeyStore.Create("unknown.key");
                nodeServerFixture.KeyStore.Create("pairing.key");
                Assert.True(new NodeIdentity(nodeId, "unknown.key", NodeKeyKind.Software, nodeIdentity.KeyName, nodeIdentity.KeyCreatedAt, "pairing.key").Write(nodeServerFixture.IdentityPath));
            }
            else if (start == "removed on the web")
            {
                await nodeServerFixture.RemoveMachineAsync(nodeId);
            }

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            NodeRemovalFlow nodeRemovalFlow = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath);

            Assert.True(await nodeRemovalFlow.RemoveAsync());

            Assert.Equal(start == "rotation not confirmed" ? 2 : 1, nodeFaultHandler.Routes.Count(x => x == "node/nodes/self/remove"));
            Assert.NotNull(await nodeServerFixture.ScalarAsync($"SELECT revoked_at FROM node.node WHERE id = '{nodeId}'"));
            AssertNothingLeft(nodeServerFixture.DirectoryPath, nodeServerFixture.KeyStore);
        }

        /// <summary>
        /// When the server cannot be told, this computer is still cleared and the answer is false; a machine that was never paired asks nothing.
        /// </summary>
        /// <param name="ending">Why the server is not told.</param>
        [Theory]
        [InlineData("offline")]
        [InlineData("refused")]
        [InlineData("not paired")]
        [InlineData("no identity")]
        public async Task NodeRemoval_ServerNotToldStillClearsThisComputer(string ending)
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string identityPath = Path.Combine(directoryPath, "identity.json");
                MemoryNodeKeyStore memoryNodeKeyStore = new();
                if (ending != "no identity")
                {
                    memoryNodeKeyStore.Create("node.key");
                    Assert.True(new NodeIdentity(ending == "not paired" ? null : Guid.NewGuid(), "node.key", NodeKeyKind.Software, null, DateTimeOffset.UtcNow).Write(identityPath));
                }

                SeedJobData(directoryPath);
                StubNodeHandler stubNodeHandler = new((httpRequestMessage, route) => ending == "offline"
                    ? throw new HttpRequestException("No network.")
                    : route == "node/session/challenge"
                        ? JsonAnswer(200, new NodeSessionChallengeResult("challenge", 60))
                        : JsonAnswer(503, new NodeErrorResult(null, "No.")));

                Assert.False(await new NodeRemovalFlow(memoryNodeKeyStore, ClientOf(stubNodeHandler), identityPath).RemoveAsync());

                Assert.Equal(ending is "not paired" or "no identity", stubNodeHandler.Routes.Count == 0);
                AssertNothingLeft(directoryPath, memoryNodeKeyStore);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// Nothing is removed while the identity file cannot be read or deleted: the answer is null and the file, the key and the job data stay.
        /// </summary>
        [MediumFact]
        public async Task NodeRemoval_UnusableIdentityFileRemovesNothing()
        {
            foreach (string ending in new[] { "held", "read only" })
            {
                await RemovalOfAnUnusableIdentityAsync(ending);
            }
        }

        // One removal while the identity file is held by another program, or may not be deleted.
        private static async Task RemovalOfAnUnusableIdentityAsync(string ending)
        {
            string directoryPath = NewNodeDirectory();
            string identityPath = Path.Combine(directoryPath, "identity.json");
            try
            {
                MemoryNodeKeyStore memoryNodeKeyStore = new();
                memoryNodeKeyStore.Create("node.key");
                Assert.True(new NodeIdentity(Guid.NewGuid(), "node.key", NodeKeyKind.Software, null, DateTimeOffset.UtcNow).Write(identityPath));
                (Guid jobId_Held, Guid jobId_Ended) = SeedJobData(directoryPath);
                StubNodeHandler stubNodeHandler = new((httpRequestMessage, route) => JsonAnswer(503, new NodeErrorResult(null, "No.")));
                NodeRemovalFlow nodeRemovalFlow = new(memoryNodeKeyStore, ClientOf(stubNodeHandler), identityPath);

                bool? result;
                if (ending == "held")
                {
                    using FileStream fileStream = new(identityPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    result = await nodeRemovalFlow.RemoveAsync();
                    Assert.Empty(stubNodeHandler.Routes);
                }
                else
                {
                    File.SetAttributes(identityPath, FileAttributes.ReadOnly);
                    result = await nodeRemovalFlow.RemoveAsync();
                }

                Assert.Null(result);
                Assert.True(File.Exists(identityPath));
                Assert.Equal(["node.key"], memoryNodeKeyStore.Names);
                Assert.Equal(jobId_Held, Assert.Single(new NodeJobStore(directoryPath).Entries()).JobId);
                Assert.Equal(jobId_Ended, Assert.Single(new NodeOutboxStore(directoryPath).Entries()).JobId);
            }
            finally
            {
                File.SetAttributes(identityPath, FileAttributes.Normal);
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// "Remove this machine…" shows for a connected, offline and refused machine, not before a pairing nor during one, and a click asks for the removal.
        /// </summary>
        [Fact]
        public void NodeRemoval_ButtonOfTheMainWindow()
        {
            RunSta(() =>
            {
                MainWindow mainWindow = new();
                Button button = Named<Button>(mainWindow, "Button_Remove");
                mainWindow.SetData(new NodeSettingOptions(), null, false);
                Assert.Equal(Visibility.Collapsed, button.Visibility);

                mainWindow.SetData(new NodeSettingOptions(), null, true);
                foreach (NodeSessionState nodeSessionState in new[] { NodeSessionState.Connected, NodeSessionState.Offline, NodeSessionState.Refused, NodeSessionState.UpdateRequired })
                {
                    mainWindow.SetSessionState(nodeSessionState);
                    Assert.Equal(Visibility.Visible, button.Visibility);
                }

                mainWindow.ShowPairing();
                Assert.Equal(Visibility.Collapsed, button.Visibility);
                mainWindow.EndPairing(null);
                Assert.Equal(Visibility.Visible, button.Visibility);

                int requests = 0;
                mainWindow.RemoveRequested += (sender, eventArgs) => requests++;
                Click(mainWindow, "Button_Remove");
                Assert.Equal(1, requests);

                mainWindow.Close();
                return Task.CompletedTask;
            });
        }

        private static void AssertNothingLeft(string directoryPath, MemoryNodeKeyStore memoryNodeKeyStore)
        {
            Assert.False(File.Exists(Path.Combine(directoryPath, "identity.json")));
            Assert.Empty(memoryNodeKeyStore.Names);
            Assert.Empty(new NodeJobStore(directoryPath).Entries());
            Assert.Empty(new NodeOutboxStore(directoryPath).Entries());
        }
    }
}
