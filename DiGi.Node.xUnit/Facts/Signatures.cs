using DiGi.Node.Constants;
using System;
using System.Security.Cryptography;
using System.Text;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        private static readonly Guid nodeId_Signed = new("5b0c1d2e-3f40-4152-8637-48596a7b8c9d");

        /// <summary>
        /// Pins the texts a machine signs. They are a wire contract: the tray and the server must build the same bytes.
        /// </summary>
        [Fact]
        public void SignatureBytes_Texts()
        {
            string id = "5b0c1d2e-3f40-4152-8637-48596a7b8c9d";

            Assert.Equal("digi-node-pairing\ndevice-1", Utf8Text(Query.PairingSignatureBytes("device-1")));
            Assert.Equal($"digi-node-session\n{id}\nchallenge-1", Utf8Text(Query.SessionSignatureBytes(nodeId_Signed, "challenge-1")));
            Assert.Equal($"digi-node-rotate\n{id}\nchallenge-1\nkey-1", Utf8Text(Query.KeyRotationSignatureBytes(nodeId_Signed, "challenge-1", "key-1")));
            Assert.Equal($"digi-node-consent\n{id}\nchallenge-1\nba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Utf8Text(Query.ConsentSignatureBytes(nodeId_Signed, "challenge-1", "abc")));
            Assert.Equal($"digi-node-remove\n{id}\nchallenge-1", Utf8Text(Query.RemovalSignatureBytes(nodeId_Signed, "challenge-1")));
        }

        /// <summary>
        /// Verifies that no text is made from a missing part, or from a part that holds a line break and could so pass for two lines.
        /// </summary>
        [Fact]
        public void SignatureBytes_Refused()
        {
            foreach (string? text in new[] { null, "", " ", "a\nb", "a\rb" })
            {
                Assert.Null(Query.PairingSignatureBytes(text));
                Assert.Null(Query.SessionSignatureBytes(nodeId_Signed, text));
                Assert.Null(Query.KeyRotationSignatureBytes(nodeId_Signed, text, "key-1"));
                Assert.Null(Query.KeyRotationSignatureBytes(nodeId_Signed, "challenge-1", text));
                Assert.Null(Query.ConsentSignatureBytes(nodeId_Signed, text, "abc"));
                Assert.Null(Query.RemovalSignatureBytes(nodeId_Signed, text));
            }

            Assert.Null(Query.ConsentSignatureBytes(nodeId_Signed, "challenge-1", null));
            Assert.Null(Query.SessionSignatureBytes(Guid.Empty, "challenge-1"));
            Assert.Null(Query.KeyRotationSignatureBytes(Guid.Empty, "challenge-1", "key-1"));
            Assert.Null(Query.ConsentSignatureBytes(Guid.Empty, "challenge-1", "abc"));
            Assert.Null(Query.RemovalSignatureBytes(Guid.Empty, "challenge-1"));
        }

        /// <summary>
        /// Verifies that a signature of a machine is accepted only for the text and key it was made with, so one made for one purpose opens no other route.
        /// </summary>
        [Fact]
        public void IsNodeSignatureValid_Cases()
        {
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa eCDsa_Other = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            string publicKey = System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo());
            byte[] bytes = Query.SessionSignatureBytes(nodeId_Signed, "challenge-1")!;
            string signature = System.Convert.ToBase64String(eCDsa.SignData(bytes, HashAlgorithmName.SHA256));

            Assert.True(Query.IsNodeSignatureValid(publicKey, bytes, signature));

            Assert.False(Query.IsNodeSignatureValid(publicKey, Query.RemovalSignatureBytes(nodeId_Signed, "challenge-1"), signature));
            Assert.False(Query.IsNodeSignatureValid(publicKey, Query.SessionSignatureBytes(nodeId_Signed, "challenge-2"), signature));
            Assert.False(Query.IsNodeSignatureValid(System.Convert.ToBase64String(eCDsa_Other.ExportSubjectPublicKeyInfo()), bytes, signature));
            Assert.False(Query.IsNodeSignatureValid(publicKey, bytes, System.Convert.ToBase64String(eCDsa.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))));
            Assert.False(Query.IsNodeSignatureValid(publicKey, bytes, "not base64"));
            Assert.False(Query.IsNodeSignatureValid(publicKey, bytes, null));
            Assert.False(Query.IsNodeSignatureValid(publicKey, null, signature));
            Assert.False(Query.IsNodeSignatureValid(null, bytes, signature));
            Assert.False(Query.IsNodeSignatureValid("not base64", bytes, signature));
        }

        /// <summary>
        /// Verifies that the alphabet of the user code has 31 characters, each once, and none that reads like another.
        /// </summary>
        [Fact]
        public void UserCodeAlphabet_Unambiguous()
        {
            Assert.Equal(31, new System.Collections.Generic.HashSet<char>(Default.UserCodeAlphabet).Count);
            Assert.Equal(31, Default.UserCodeAlphabet.Length);
            Assert.DoesNotContain(Default.UserCodeAlphabet, x => "01OIL".Contains(x) || char.IsLower(x));
        }

        private static string? Utf8Text(byte[]? bytes) => bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }
}
