using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a fully set identity survives the serialization round trip member by member.
        /// </summary>
        [Fact]
        public void NodeIdentityFile_SerializationCheck()
        {
            NodeIdentity nodeIdentity = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "node.key", NodeKeyKind.Tpm, "pending.key", new DateTimeOffset(2026, 12, 1, 8, 30, 15, 123, TimeSpan.FromHours(1)), "pairing.key");

            DiGi.Core.xUnit.Query.SerializationCheck(nodeIdentity);

            NodeIdentity copy = new(nodeIdentity);

            Assert.Equal(nodeIdentity.NodeId, copy.NodeId);
            Assert.Equal(nodeIdentity.KeyName, copy.KeyName);
            Assert.Equal(nodeIdentity.KeyKind, copy.KeyKind);
            Assert.Equal(nodeIdentity.PendingKeyName, copy.PendingKeyName);
            Assert.Equal(nodeIdentity.KeyCreatedAt, copy.KeyCreatedAt);
            Assert.Equal("pairing.key", copy.PairingKeyName);

            NodeIdentity nodeIdentity_Read = new(nodeIdentity.ToJsonObject());
            Assert.Equal(nodeIdentity.KeyCreatedAt, nodeIdentity_Read.KeyCreatedAt);
            Assert.Equal("pairing.key", nodeIdentity_Read.PairingKeyName);
        }

        /// <summary>
        /// Verifies that writing and reading an identity file gives the same members, and that the written JSON holds exactly the six identity properties plus "_type".
        /// </summary>
        [Fact]
        public void NodeIdentityFile_WriteThenRead()
        {
            string directoryPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

            try
            {
                string filePath = Path.Combine(directoryPath, "identity.json");
                NodeIdentity nodeIdentity = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "node.key", NodeKeyKind.Tpm, "pending.key", new DateTimeOffset(2026, 12, 1, 8, 30, 15, 123, TimeSpan.Zero), "pairing.key");

                Assert.True(DiGi.Node.UI.Modify.Write(nodeIdentity, filePath));

                NodeIdentity? readNodeIdentity = DiGi.Node.UI.Create.NodeIdentity(filePath);

                Assert.NotNull(readNodeIdentity);
                Assert.Equal(nodeIdentity.NodeId, readNodeIdentity.NodeId);
                Assert.Equal(nodeIdentity.KeyName, readNodeIdentity.KeyName);
                Assert.Equal(nodeIdentity.KeyKind, readNodeIdentity.KeyKind);
                Assert.Equal(nodeIdentity.PendingKeyName, readNodeIdentity.PendingKeyName);
                Assert.Equal(nodeIdentity.KeyCreatedAt, readNodeIdentity.KeyCreatedAt);
                Assert.Equal("pairing.key", readNodeIdentity.PairingKeyName);

                string text = File.ReadAllText(filePath);
                JsonObject? jsonObject = JsonNode.Parse(text) as JsonObject;

                Assert.NotNull(jsonObject);
                Assert.Contains("NodeId", jsonObject!.Select(pair => pair.Key));
                Assert.Contains("KeyName", jsonObject.Select(pair => pair.Key));
                Assert.Contains("KeyKind", jsonObject.Select(pair => pair.Key));
                Assert.Contains("PendingKeyName", jsonObject.Select(pair => pair.Key));
                Assert.Contains("KeyCreatedAt", jsonObject.Select(pair => pair.Key));
                Assert.Contains("PairingKeyName", jsonObject.Select(pair => pair.Key));
                Assert.Contains("_type", jsonObject.Select(pair => pair.Key));
                Assert.Equal(7, jsonObject.Count);
            }
            finally
            {
                if (Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }

        /// <summary>
        /// Verifies that a missing file, a null path and a damaged file each give null.
        /// </summary>
        [Fact]
        public void NodeIdentityFile_UnusablePathsGiveNull()
        {
            string directoryPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

            try
            {
                string missingFilePath = Path.Combine(directoryPath, "missing.json");
                string damagedFilePath = Path.Combine(directoryPath, "damaged.json");

                Directory.CreateDirectory(directoryPath);
                File.WriteAllText(damagedFilePath, "{ not json");

                Assert.Null(DiGi.Node.UI.Create.NodeIdentity(missingFilePath));
                Assert.Null(DiGi.Node.UI.Create.NodeIdentity(null));
                Assert.Null(DiGi.Node.UI.Create.NodeIdentity(damagedFilePath));
            }
            finally
            {
                if (Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }

        /// <summary>
        /// Verifies that an atomic write creates a missing parent directory, replaces an existing file, writes UTF-8 without a byte order mark, and leaves no ".tmp" file.
        /// </summary>
        [Fact]
        public void NodeIdentityFile_WriteAllTextAtomically()
        {
            string directoryPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

            try
            {
                string filePath = Path.Combine(directoryPath, "nested", "identity.json");

                Assert.True(DiGi.Node.UI.Modify.WriteAllTextAtomically(filePath, "first"));
                Assert.Equal("first", File.ReadAllText(filePath));
                Assert.False(File.Exists(filePath + ".tmp"));

                Assert.True(DiGi.Node.UI.Modify.WriteAllTextAtomically(filePath, "second"));
                Assert.Equal("second", File.ReadAllText(filePath));
                Assert.False(File.Exists(filePath + ".tmp"));

                byte[] bytes = File.ReadAllBytes(filePath);

                Assert.Equal(6, bytes.Length);
                Assert.Equal((byte)'s', bytes[0]);
                Assert.Equal((byte)'e', bytes[1]);
                Assert.Equal((byte)'c', bytes[2]);
                Assert.Equal((byte)'o', bytes[3]);
                Assert.Equal((byte)'n', bytes[4]);
                Assert.Equal((byte)'d', bytes[5]);
            }
            finally
            {
                if (Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }

        /// <summary>
        /// Verifies that an atomic write returns false for a null path, a white space path and a null text.
        /// </summary>
        [Fact]
        public void NodeIdentityFile_WriteAllTextAtomicallyUnusableInput()
        {
            string directoryPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

            try
            {
                string filePath = Path.Combine(directoryPath, "identity.json");

                Assert.False(DiGi.Node.UI.Modify.WriteAllTextAtomically(null, "text"));
                Assert.False(DiGi.Node.UI.Modify.WriteAllTextAtomically(" ", "text"));
                Assert.False(DiGi.Node.UI.Modify.WriteAllTextAtomically(filePath, null));
                Assert.False(File.Exists(filePath));
            }
            finally
            {
                if (Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }

        /// <summary>
        /// Verifies that a locked target keeps the old content, gives false and leaves no ".tmp" file.
        /// </summary>
        [Fact]
        public void NodeIdentityFile_WriteAllTextAtomicallyLockedTarget()
        {
            string directoryPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

            try
            {
                string filePath = Path.Combine(directoryPath, "identity.json");

                Assert.True(DiGi.Node.UI.Modify.WriteAllTextAtomically(filePath, "old"));

                using (FileStream fileStream = new(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.False(DiGi.Node.UI.Modify.WriteAllTextAtomically(filePath, "new"));
                }

                Assert.Equal("old", File.ReadAllText(filePath));
                Assert.False(File.Exists(filePath + ".tmp"));
            }
            finally
            {
                if (Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, true);
                }
            }
        }
    }
}