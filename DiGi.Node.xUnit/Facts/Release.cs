using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using System;
using System.Security.Cryptography;
using System.Text;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        private static readonly DateTimeOffset now_Release = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

        /// <summary>
        /// Pins the bytes a release key signs. The signing script and the tray must build the same ones.
        /// </summary>
        [Fact]
        public void ReleaseSignatureBytes_Texts()
        {
            byte[] bytes = Encoding.UTF8.GetBytes("{}");

            Assert.Equal("digi-node-release\n{}", Encoding.UTF8.GetString(Query.ReleaseSignatureBytes(bytes)!));
            Assert.Equal("digi-node-keys\n{}", Encoding.UTF8.GetString(Query.KeyListSignatureBytes(bytes)!));

            Assert.Null(Query.ReleaseSignatureBytes(null));
            Assert.Null(Query.ReleaseSignatureBytes([]));
            Assert.Null(Query.PurposeSignatureBytes(null, bytes));
            Assert.Null(Query.PurposeSignatureBytes(" ", bytes));
            Assert.Null(Query.PurposeSignatureBytes("a\nb", bytes));
        }

        /// <summary>
        /// Verifies that a document is read when a trusted key signed it for its purpose, and refused in every other case: another key, a foreign key with a trusted id, another purpose, no purpose, one changed byte, no signature, no keys, text that is no Base64 and a signed document that cannot be read.
        /// </summary>
        [Fact]
        public void TryGetSignedContent()
        {
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa eCDsa_Next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa eCDsa_Foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            PackageKey[] packageKeys = [ReleaseKey("current", eCDsa), ReleaseKey("next", eCDsa_Next)];

            NodeReleaseIndex nodeReleaseIndex = ReleaseIndex("0.1.1", ReleaseFile("lib/app/a.dll"));
            byte[] bytes = Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String(nodeReleaseIndex)!);

            NodeSignedContent nodeSignedContent = Signed(bytes, SignaturePurpose.Release, "current", eCDsa);
            Assert.True(nodeSignedContent.TryGetSignedContent(SignaturePurpose.Release, packageKeys, out NodeReleaseIndex? nodeReleaseIndex_Read));
            Assert.Equal("0.1.1", nodeReleaseIndex_Read!.Version);
            Assert.Equal("feed", nodeReleaseIndex_Read.Feed);
            Assert.Equal("lib/app/a.dll", Assert.Single(nodeReleaseIndex_Read.Files!).Path);

            Assert.True(Signed(bytes, SignaturePurpose.Release, "next", eCDsa_Next).TryGetSignedContent(SignaturePurpose.Release, packageKeys, out NodeReleaseIndex? _));

            void refused(NodeSignedContent? nodeSignedContent_Refused, PackageKey[]? packageKeys_Refused)
            {
                Assert.False(nodeSignedContent_Refused.TryGetSignedContent(SignaturePurpose.Release, packageKeys_Refused, out NodeReleaseIndex? nodeReleaseIndex_Refused));
                Assert.Null(nodeReleaseIndex_Refused);
            }

            refused(Signed(bytes, SignaturePurpose.Release, "foreign", eCDsa_Foreign), packageKeys);
            refused(Signed(bytes, SignaturePurpose.Release, "current", eCDsa_Foreign), packageKeys);
            refused(Signed(bytes, SignaturePurpose.KeyList, "current", eCDsa), packageKeys);
            refused(new NodeSignedContent(System.Convert.ToBase64String(bytes), Signature(bytes, "current", eCDsa)), packageKeys);
            refused(new NodeSignedContent(nodeSignedContent.Content, null), packageKeys);
            refused(new NodeSignedContent("no Base64", nodeSignedContent.Signature), packageKeys);
            refused(null, packageKeys);
            refused(nodeSignedContent, []);
            refused(nodeSignedContent, null);

            byte[] bytes_Changed = [.. bytes];
            bytes_Changed[^2] ^= 1;
            refused(new NodeSignedContent(System.Convert.ToBase64String(bytes_Changed), nodeSignedContent.Signature), packageKeys);

            refused(Signed(Encoding.UTF8.GetBytes("{"), SignaturePurpose.Release, "current", eCDsa), packageKeys);
        }

        /// <summary>
        /// Verifies that a field a newer release adds to the index does not stop an older tray from reading it, or that tray could never be updated.
        /// </summary>
        [Fact]
        public void TryGetSignedContent_UnknownField()
        {
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string json = Core.Convert.ToSystem_String(ReleaseIndex("0.1.1", ReleaseFile("a")))!;
            byte[] bytes = Encoding.UTF8.GetBytes(json.Insert(json.LastIndexOf('}'), ",\"FutureField\":{\"A\":[1]}"));

            Assert.True(Signed(bytes, SignaturePurpose.Release, "current", eCDsa).TryGetSignedContent(SignaturePurpose.Release, [ReleaseKey("current", eCDsa)], out NodeReleaseIndex? nodeReleaseIndex));
            Assert.Null(nodeReleaseIndex.RejectionMessage("0.1.0"));
        }

        /// <summary>
        /// Verifies the boundary of an update: an equal or lower version is refused and the next higher one accepted, compared as numbers and not as text.
        /// </summary>
        /// <param name="version">The offered version.</param>
        /// <param name="version_Installed">The installed version.</param>
        /// <param name="expected">Whether the offered version is an update.</param>
        [Theory]
        [InlineData("0.1.4", "0.1.3", true)]
        [InlineData("0.1.10", "0.1.9", true)]
        [InlineData("0.2.0", "0.1.9", true)]
        [InlineData("0.1.3", "0.1.3", false)]
        [InlineData("0.1.3", "0.1.3.0", false)]
        [InlineData("0.1.2", "0.1.3", false)]
        [InlineData("0.1.9", "0.1.10", false)]
        [InlineData("0.1.4-beta", "0.1.3", false)]
        [InlineData("", "0.1.3", false)]
        [InlineData(null, "0.1.3", false)]
        [InlineData("0.1.4", "unknown", false)]
        [InlineData("0.1.4", null, false)]
        public void IsVersionNewer(string? version, string? version_Installed, bool expected)
        {
            Assert.Equal(expected, Query.IsVersionNewer(version, version_Installed));
        }

        /// <summary>
        /// Verifies each rule a signed index has to keep before its release may be installed.
        /// </summary>
        [Fact]
        public void RejectionMessage_NodeReleaseIndex()
        {
            PackageFile packageFile = ReleaseFile("lib/app/a.dll");

            Assert.Null(ReleaseIndex("0.1.1", packageFile, ReleaseFile("lib/app/b.dll")).RejectionMessage("0.1.0"));

            Assert.NotNull(((NodeReleaseIndex?)null).RejectionMessage("0.1.0"));
            Assert.NotNull(ReleaseIndex("0.1.1", packageFile).RejectionMessage("0.1.1"));
            Assert.NotNull(ReleaseIndex("0.1.1", packageFile).RejectionMessage("0.1.2"));
            Assert.NotNull(ReleaseIndex("0.1.1", packageFile).RejectionMessage(null));
            Assert.NotNull(new NodeReleaseIndex("0.1.1", now_Release, "10.0.16", " ", [packageFile]).RejectionMessage("0.1.0"));
            Assert.NotNull(ReleaseIndex("0.1.1").RejectionMessage("0.1.0"));
            Assert.NotNull(ReleaseIndex("0.1.1", packageFile, ReleaseFile("LIB/app/A.dll")).RejectionMessage("0.1.0"));

            foreach (PackageFile packageFile_Refused in new PackageFile[] { new(null, new string('a', 64), 1), new("a", null, 1), new("a", new string('a', 63), 1), new("a", new string('A', 64), 1), new("a", new string('g', 64), 1), new("a", new string('a', 64), -1) })
            {
                Assert.NotNull(ReleaseIndex("0.1.1", packageFile_Refused).RejectionMessage("0.1.0"));
            }
        }

        /// <summary>
        /// Verifies the serial and the validity of a list of server keys: a lower serial is refused, an equal one accepted, and the end of the validity is the last valid moment.
        /// </summary>
        [Fact]
        public void RejectionMessage_PackageKeyList()
        {
            static PackageKeyList list(int serial, DateTimeOffset? validUntil) => new(serial, now_Release, validUntil, []);

            Assert.Null(list(5, now_Release).RejectionMessage(4, now_Release));
            Assert.Null(list(5, now_Release).RejectionMessage(5, now_Release));

            Assert.NotNull(list(5, now_Release).RejectionMessage(6, now_Release));
            Assert.NotNull(list(5, now_Release).RejectionMessage(5, now_Release.AddTicks(1)));
            Assert.NotNull(list(5, null).RejectionMessage(5, now_Release));
            Assert.NotNull(list(0, now_Release).RejectionMessage(0, now_Release));
            Assert.NotNull(((PackageKeyList?)null).RejectionMessage(0, now_Release));
        }

        /// <summary>
        /// Verifies that only the files of a release may be asked for by name.
        /// </summary>
        /// <param name="fileName">The name.</param>
        /// <param name="expected">Whether the file may be downloaded.</param>
        [Theory]
        [InlineData("release-index.json", true)]
        [InlineData("DiGi.Node-win-Setup.exe", true)]
        [InlineData("DiGi.Node-0.1.12-stable-full.nupkg", true)]
        [InlineData("DiGi.Node-0.1.12-stable-delta.nupkg", true)]
        [InlineData("release.json", false)]
        [InlineData("keylist.json", false)]
        [InlineData("Node.json", false)]
        [InlineData("digi.node-win-setup.exe", false)]
        [InlineData("DiGi.Node-0.1-stable-full.nupkg", false)]
        [InlineData("DiGi.Node-0.1.12-beta-full.nupkg", false)]
        [InlineData("DiGi.Node.Trial-0.1.12-stable-full.nupkg", false)]
        [InlineData("DiGi.Node-0.1.12-stable-full.nupkg\n", false)]
        [InlineData("DiGi.Node-0.1.12-stable-full.nupkg:stream", false)]
        [InlineData("../DiGi.Node-win-Setup.exe", false)]
        [InlineData("..\\release-index.json", false)]
        [InlineData("DiGi.Node-win-Setup.exe ", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsReleaseFileName(string? fileName, bool expected)
        {
            Assert.Equal(expected, Query.IsReleaseFileName(fileName));
        }

        private static PackageKey ReleaseKey(string keyId, ECDsa eCDsa)
        {
            return new PackageKey(keyId, System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()));
        }

        private static PackageFile ReleaseFile(string path)
        {
            return new PackageFile(path, new string('a', 64), 1);
        }

        private static NodeReleaseIndex ReleaseIndex(string version, params PackageFile[] packageFiles)
        {
            return new NodeReleaseIndex(version, now_Release, "10.0.16", "feed", packageFiles);
        }

        private static PackageSignature Signature(byte[] bytes, string keyId, ECDsa eCDsa)
        {
            return new PackageSignature(NodeSignatureAlgorithm.EcdsaP256Sha256, keyId, System.Convert.ToBase64String(eCDsa.SignData(bytes, HashAlgorithmName.SHA256)));
        }

        private static NodeSignedContent Signed(byte[] bytes, string purpose, string keyId, ECDsa eCDsa)
        {
            return new NodeSignedContent(System.Convert.ToBase64String(bytes), Signature(Query.PurposeSignatureBytes(purpose, bytes)!, keyId, eCDsa));
        }
    }
}
