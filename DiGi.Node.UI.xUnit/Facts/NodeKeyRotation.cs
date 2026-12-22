using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // The requests of one rotation: the session of the current key, the registration, the session of the new key, its confirmation.
        private static readonly string[] rotationRoutes = ["node/session/challenge", "node/session", "node/session/challenge", "node/key/rotate", "node/session/challenge", "node/session", "node/key/rotate/confirm"];

        /// <summary>
        /// Verifies a full rotation against the real routes, also over a key of the next name that a power cut left behind: the server accepts the new key, identity.json names it and the old key is deleted only after that.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyRotation_Full()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            await nodeServerFixture.PairAsync();

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);

            Assert.False(await nodeSession.RotateKeyAsync());
            Assert.Empty(nodeFaultHandler.Routes);

            nodeServerFixture.MakeRotationDue();
            NodeIdentity nodeIdentity_Old = ReadNodeIdentity(nodeServerFixture.IdentityPath);
            string keyName_Next = DiGi.Node.UI.Query.NextNodeKeyName(nodeIdentity_Old.KeyName, nodeIdentity_Old.NodeId!.Value);
            nodeServerFixture.KeyStore.Create(keyName_Next);
            string? publicKey_Orphan = nodeServerFixture.KeyStore.PublicKey(keyName_Next);

            Assert.True(await nodeSession.RotateKeyAsync());
            Assert.Equal(rotationRoutes, nodeFaultHandler.Routes);

            NodeIdentity nodeIdentity = ReadNodeIdentity(nodeServerFixture.IdentityPath);
            Assert.Equal(keyName_Next, nodeIdentity.KeyName);
            Assert.EndsWith("-2", nodeIdentity.KeyName);
            Assert.Null(nodeIdentity.PendingKeyName);
            Assert.Equal(nodeServerFixture.Clock.UtcNow, nodeIdentity.KeyCreatedAt);
            Assert.Equal([keyName_Next], nodeServerFixture.KeyStore.Names);
            Assert.NotEqual(publicKey_Orphan, nodeServerFixture.KeyStore.PublicKey(keyName_Next));
            Assert.Contains(nodeIdentity_Old.KeyName!, nodeServerFixture.KeyStore.Deleted);
            Assert.Empty(nodeServerFixture.PrematureDeletes);

            (string? publicKey, string? pendingPublicKey) = await nodeServerFixture.ServerKeysAsync(nodeIdentity.NodeId);
            Assert.Equal(nodeServerFixture.KeyStore.PublicKey(keyName_Next), publicKey);
            Assert.Null(pendingPublicKey);

            // The session of the rotation serves on, and no rotation is due.
            Assert.NotNull(await nodeSession.GetTokenAsync());
            Assert.Equal(rotationRoutes.Length, nodeFaultHandler.Routes.Count);
            Assert.False(nodeSession.IsKeyRotationDue);
        }

        /// <summary>
        /// Verifies for every request of a rotation that a request that never reaches the server, followed by a restart, leaves a key the server accepts and a rotation that completes.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyRotation_EveryRequestLost()
        {
            await InterruptedRotationsAsync(false);
        }

        /// <summary>
        /// Verifies for every request of a rotation that an answer lost after the server handled the request, followed by a restart, leaves a key the server accepts and a rotation that completes.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyRotation_EveryAnswerLost()
        {
            await InterruptedRotationsAsync(true);
        }

        /// <summary>
        /// Verifies that after a lost confirmation a second interruption at any request of the recovery, before it reaches the server, still ends in a completed rotation.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyRotation_RecoveryWithALostRequest()
        {
            await InterruptedRecoveriesAsync(false);
        }

        /// <summary>
        /// Verifies that after a lost confirmation a second interruption at any request of the recovery, with its answer lost, still ends in a completed rotation.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyRotation_RecoveryWithALostAnswer()
        {
            await InterruptedRecoveriesAsync(true);
        }

        /// <summary>
        /// Verifies that a process whose confirmation answer was lost recovers with its next request and keeps the time of the new key, so that it is not rotated again.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyRotation_LostConfirmationRecoversWithoutRestart()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            await nodeServerFixture.PairAsync();
            nodeServerFixture.MakeRotationDue();

            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
            nodeFaultHandler.Fail(rotationRoutes.Length - 1, true);
            Assert.False(await nodeSession.RotateKeyAsync());
            NodeIdentity nodeIdentity_Pending = ReadNodeIdentity(nodeServerFixture.IdentityPath);
            Assert.Equal(2, nodeServerFixture.KeyStore.Names.Count);

            DateTimeOffset confirmedAt = nodeServerFixture.Clock.UtcNow;
            nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(2);
            Assert.NotNull(await nodeSession.GetTokenAsync());

            NodeIdentity nodeIdentity = ReadNodeIdentity(nodeServerFixture.IdentityPath);
            Assert.Equal(nodeIdentity_Pending.PendingKeyName, nodeIdentity.KeyName);
            Assert.Null(nodeIdentity.PendingKeyName);
            Assert.Equal(confirmedAt, nodeIdentity.KeyCreatedAt);
            Assert.False(nodeSession.IsKeyRotationDue);
            Assert.Equal([nodeIdentity.KeyName!], nodeServerFixture.KeyStore.Names);
            Assert.Empty(nodeServerFixture.PrematureDeletes);
        }

        /// <summary>
        /// Verifies that a pending key Windows can no longer open, not yet confirmed, is dropped and replaced, and the rotation completes.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyRotation_UnopenablePendingKeyIsReplaced()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            await nodeServerFixture.PairAsync();
            nodeServerFixture.MakeRotationDue();
            string keyName = ReadNodeIdentity(nodeServerFixture.IdentityPath).KeyName!;

            // The server registered the pending key and never saw its confirmation.
            await RotateWithFaultAsync(nodeServerFixture, rotationRoutes.Length - 1, false);
            NodeIdentity nodeIdentity_Pending = ReadNodeIdentity(nodeServerFixture.IdentityPath);
            string? publicKey_Lost = nodeServerFixture.KeyStore.PublicKey(nodeIdentity_Pending.PendingKeyName);
            nodeServerFixture.KeyStore.Unopenable.Add(nodeIdentity_Pending.PendingKeyName!);

            nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(2);
            List<string> failures = [];
            await ConvergeAsync(nodeServerFixture, keyName, "unopenable pending key", failures);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
            Assert.NotEqual(publicKey_Lost, (await nodeServerFixture.ServerKeysAsync(nodeIdentity_Pending.NodeId)).PublicKey);
        }

        /// <summary>
        /// Verifies that a pending key that cannot be opened after the server accepted it leads to a refused machine that deletes nothing, and that the machine recovers when Windows opens the key again.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeKeyRotation_UnopenableConfirmedKeyIsKept()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            await nodeServerFixture.PairAsync();
            nodeServerFixture.MakeRotationDue();
            string keyName = ReadNodeIdentity(nodeServerFixture.IdentityPath).KeyName!;

            await RotateWithFaultAsync(nodeServerFixture, rotationRoutes.Length - 1, true);
            string text = File.ReadAllText(nodeServerFixture.IdentityPath);
            List<string> names = nodeServerFixture.KeyStore.Names;
            string pendingKeyName = ReadNodeIdentity(nodeServerFixture.IdentityPath).PendingKeyName!;
            nodeServerFixture.KeyStore.Unopenable.Add(pendingKeyName);

            (NodeWebAPIClient nodeWebAPIClient, _) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
            for (int i = 0; i < 3; i++)
            {
                nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(2);
                Assert.Null(await nodeSession.GetTokenAsync());
            }

            Assert.Equal(NodeSessionState.Refused, nodeSession.State);
            Assert.False(await nodeSession.RotateKeyAsync());
            Assert.Equal(names, nodeServerFixture.KeyStore.Names);
            Assert.Equal(text, File.ReadAllText(nodeServerFixture.IdentityPath));

            nodeServerFixture.KeyStore.Unopenable.Remove(pendingKeyName);
            nodeServerFixture.Clock.UtcNow += TimeSpan.FromHours(2);
            Assert.NotNull(await nodeSession.GetTokenAsync());
            Assert.Equal(NodeSessionState.Connected, nodeSession.State);

            nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(2);
            List<string> failures = [];
            await ConvergeAsync(nodeServerFixture, keyName, "key opened again", failures);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        // After a restart: a session opens, the rotation completes and exactly the key identity.json names is the one the server accepts.
        private static async Task ConvergeAsync(NodeServerFixture nodeServerFixture, string keyName_Original, string context, List<string> failures)
        {
            try
            {
                (NodeWebAPIClient nodeWebAPIClient, _) = nodeServerFixture.Client();
                using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
                Assert.NotNull(await nodeSession.GetTokenAsync());

                for (int i = 0; i < 3 && nodeSession.IsKeyRotationDue; i++)
                {
                    nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(2);
                    Assert.True(await nodeSession.RotateKeyAsync());
                }

                NodeIdentity nodeIdentity = ReadNodeIdentity(nodeServerFixture.IdentityPath);
                Assert.False(nodeSession.IsKeyRotationDue);
                Assert.Null(nodeIdentity.PendingKeyName);
                Assert.NotEqual(keyName_Original, nodeIdentity.KeyName);
                Assert.Equal([nodeIdentity.KeyName!], nodeServerFixture.KeyStore.Names);
                Assert.Empty(nodeServerFixture.PrematureDeletes);

                (string? publicKey, string? pendingPublicKey) = await nodeServerFixture.ServerKeysAsync(nodeIdentity.NodeId);
                Assert.Equal(nodeServerFixture.KeyStore.PublicKey(nodeIdentity.KeyName), publicKey);
                Assert.Null(pendingPublicKey);

                using NodeSession nodeSession_Next = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
                nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(2);
                Assert.NotNull(await nodeSession_Next.GetTokenAsync());
            }
            catch (Xunit.Sdk.XunitException xunitException)
            {
                failures.Add($"{context}: {xunitException.Message}");
            }
        }

        // The confirmation answer is lost first; the second fault walks through the requests of the next start.
        private static async Task InterruptedRecoveriesAsync(bool loseAnswer)
        {
            List<string> failures = [];
            int interrupted = 0;
            for (int i = 0; i < 16; i++)
            {
                await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
                Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
                await nodeServerFixture.PairAsync();
                nodeServerFixture.MakeRotationDue();
                string keyName = ReadNodeIdentity(nodeServerFixture.IdentityPath).KeyName!;

                await RotateWithFaultAsync(nodeServerFixture, rotationRoutes.Length - 1, true);

                (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
                nodeFaultHandler.Fail(i, loseAnswer);
                using (NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock))
                {
                    await nodeSession.GetTokenAsync();
                    await nodeSession.RotateKeyAsync();
                }

                if (!nodeFaultHandler.Faulted)
                {
                    break;
                }

                interrupted++;
                nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(2);
                await ConvergeAsync(nodeServerFixture, keyName, $"request {i} of the recovery ({nodeFaultHandler.Routes[i]})", failures);
            }

            Assert.True(interrupted >= 7, $"Only {interrupted} requests of the recovery were interrupted.");
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        private static async Task InterruptedRotationsAsync(bool loseAnswer)
        {
            List<string> failures = [];
            for (int i = 0; i < rotationRoutes.Length; i++)
            {
                await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
                Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
                await nodeServerFixture.PairAsync();
                nodeServerFixture.MakeRotationDue();
                NodeIdentity nodeIdentity = ReadNodeIdentity(nodeServerFixture.IdentityPath);

                await RotateWithFaultAsync(nodeServerFixture, i, loseAnswer);

                // At the moment of the interruption a key of this machine is the one the server accepts.
                string? publicKey = (await nodeServerFixture.ServerKeysAsync(nodeIdentity.NodeId)).PublicKey;
                Assert.Contains(publicKey, nodeServerFixture.KeyStore.Names.Select(nodeServerFixture.KeyStore.PublicKey));

                nodeServerFixture.Clock.UtcNow += TimeSpan.FromMinutes(2);
                await ConvergeAsync(nodeServerFixture, nodeIdentity.KeyName!, $"request {i} ({rotationRoutes[i]})", failures);
            }

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        private static async Task RotateWithFaultAsync(NodeServerFixture nodeServerFixture, int index, bool loseAnswer)
        {
            (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler nodeFaultHandler) = nodeServerFixture.Client();
            using NodeSession nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, nodeServerFixture.Clock);
            nodeFaultHandler.Fail(index, loseAnswer);

            Assert.False(await nodeSession.RotateKeyAsync());
            Assert.True(nodeFaultHandler.Faulted);
            Assert.Equal(rotationRoutes.Take(index + 1), nodeFaultHandler.Routes);
        }
    }
}
