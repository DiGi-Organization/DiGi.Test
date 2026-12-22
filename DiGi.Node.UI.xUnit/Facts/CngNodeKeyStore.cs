using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Interfaces;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the node key in the real key storage of Windows: a 91 byte SubjectPublicKeyInfo, a 64 byte signature the server accepts, the same key after reopening, no export of the private part, and nothing left after deletion. Writes where the key was kept to the reports folder.
        /// </summary>
        [MediumSkippableFact]
        public void CngNodeKeyStore_CreateSignReopenDelete()
        {
            string name = "DiGi.Node.UI.xUnit-" + Guid.NewGuid().ToString("N");
            CngNodeKeyStore cngNodeKeyStore = new();

            try
            {
                Assert.Null(cngNodeKeyStore.Open(name));
                Assert.Null(cngNodeKeyStore.Create(" "));

                string publicKey;
                NodeKeyKind nodeKeyKind;
                byte[] bytes = [1, 2, 3];
                INodeKey? nodeKey_Disposed;

                using (INodeKey? nodeKey = cngNodeKeyStore.Create(name))
                {
                    Skip.If(nodeKey is null, "Windows refused to create a key in every key storage.");
                    nodeKey_Disposed = nodeKey;

                    publicKey = nodeKey.PublicKey;
                    nodeKeyKind = nodeKey.KeyKind;
                    Assert.Equal(name, nodeKey.Name);
                    Assert.Equal(91, System.Convert.FromBase64String(publicKey).Length);
                    Assert.True(nodeKeyKind is NodeKeyKind.Tpm or NodeKeyKind.Software);

                    byte[]? signature = nodeKey.Sign(bytes);
                    Assert.NotNull(signature);
                    Assert.Equal(64, signature.Length);
                    Assert.True(DiGi.Node.Query.IsNodeSignatureValid(publicKey, bytes, System.Convert.ToBase64String(signature)));
                    Assert.False(DiGi.Node.Query.IsNodeSignatureValid(publicKey, [1, 2, 4], System.Convert.ToBase64String(signature)));
                    Assert.Null(nodeKey.Sign(null));
                }

                File.WriteAllText(Path.Combine(Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly())!, "CngNodeKeyStore_KeyKind.txt"), nodeKeyKind.ToString());

                Assert.Null(nodeKey_Disposed.Sign(bytes));

                // A taken name is not overwritten.
                Assert.Null(cngNodeKeyStore.Create(name));

                using (INodeKey? nodeKey = cngNodeKeyStore.Open(name))
                {
                    Assert.NotNull(nodeKey);
                    Assert.Equal(publicKey, nodeKey.PublicKey);
                    Assert.Equal(nodeKeyKind, nodeKey.KeyKind);
                }

                CngProvider cngProvider = nodeKeyKind == NodeKeyKind.Tpm ? CngProvider.MicrosoftPlatformCryptoProvider : CngProvider.MicrosoftSoftwareKeyStorageProvider;
                using (CngKey cngKey = CngKey.Open(name, cngProvider))
                {
                    Assert.Equal(CngExportPolicies.None, cngKey.ExportPolicy);
                    Assert.ThrowsAny<CryptographicException>(() => cngKey.Export(CngKeyBlobFormat.Pkcs8PrivateBlob));
                    Assert.ThrowsAny<CryptographicException>(() => cngKey.Export(CngKeyBlobFormat.EccPrivateBlob));
                }

                Assert.True(cngNodeKeyStore.Delete(name));
                Assert.Null(cngNodeKeyStore.Open(name));
                Assert.True(cngNodeKeyStore.Delete(name));
            }
            finally
            {
                cngNodeKeyStore.Delete(name);
            }
        }
    }
}
