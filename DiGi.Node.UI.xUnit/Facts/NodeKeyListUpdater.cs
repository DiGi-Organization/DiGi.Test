using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A data folder with a list of server keys, a release key and a server of its own.
        /// </summary>
        private sealed class KeyListPlace : IDisposable
        {
            private readonly ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            /// <summary>What the server answers; null is 404.</summary>
            public string? Answer { get; set; }

            public string DirectoryPath { get; } = NewNodeDirectory();

            public DateTimeOffset Now { get; set; } = new(2027, 1, 10, 0, 0, 0, TimeSpan.Zero);

            public string FilePath => Path.Combine(DirectoryPath, "keylist.json");

            public int Requests { get; private set; }

            public HttpStatusCode HttpStatusCode { get; set; } = HttpStatusCode.OK;

            public string Signed(int serial, string keyId = "server-1", int days = 90, string purpose = "digi-node-keys", ECDsa? eCDsa = null)
            {
                PackageKeyList packageKeyList = new(serial, Now, Now.AddDays(days), [new PackageKey(keyId, "AAAA")]);
                byte[] bytes = Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String(packageKeyList)!);
                byte[] bytes_Signature = (eCDsa ?? this.eCDsa).SignData(DiGi.Node.Query.PurposeSignatureBytes(purpose, bytes)!, HashAlgorithmName.SHA256);
                return Core.Convert.ToSystem_String(new NodeSignedContent(System.Convert.ToBase64String(bytes), new PackageSignature(NodeSignatureAlgorithm.EcdsaP256Sha256, "release", System.Convert.ToBase64String(bytes_Signature))))!;
            }

            /// <summary>A start of the tray: nothing but the file is left of the one before.</summary>
            public NodeKeyListUpdater Start(Func<TimeSpan, CancellationToken, Task>? delayAsync = null, bool hasKey = true)
            {
                HttpClient httpClient = new(new StubNodeHandler((_, route) =>
                {
                    Requests++;
                    Assert.Equal("node/releases/keys", route);
                    return Answer is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode) { Content = new StringContent(Answer) };
                })) { BaseAddress = new Uri("https://localhost/node/releases/") };
                List<PackageKey> packageKeys = hasKey ? [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))] : [];
                return new NodeKeyListUpdater(httpClient, packageKeys, FilePath, new KeyListClock(this), TimeSpan.FromSeconds(5), delayAsync);
            }

            public void Dispose()
            {
                eCDsa.Dispose();
                Modify.TryDeleteDirectory(DirectoryPath, 10);
            }

            private sealed class KeyListClock(KeyListPlace keyListPlace) : TimeProvider
            {
                public override DateTimeOffset GetUtcNow()
                {
                    return keyListPlace.Now;
                }
            }
        }

        /// <summary>
        /// The list of the server is taken and stored, and the next start has it without the server. A higher serial replaces it, and a key it leaves out is gone.
        /// </summary>
        [Fact]
        public async Task NodeKeyListUpdater_StoresTheNewest()
        {
            using KeyListPlace keyListPlace = new();
            keyListPlace.Answer = keyListPlace.Signed(7);
            using (NodeKeyListUpdater nodeKeyListUpdater = keyListPlace.Start())
            {
                Assert.Equal((0, null), (nodeKeyListUpdater.Serial, nodeKeyListUpdater.PackageKeyList));
                Assert.True(await nodeKeyListUpdater.CheckAsync());
                Assert.Equal("server-1", Assert.Single(nodeKeyListUpdater.PackageKeyList!.ServerKeys!).KeyId);
            }

            Assert.Equal(["keylist.json"], Directory.GetFiles(keyListPlace.DirectoryPath).Select(x => Path.GetFileName(x)));

            keyListPlace.HttpStatusCode = HttpStatusCode.ServiceUnavailable;
            using NodeKeyListUpdater nodeKeyListUpdater_Later = keyListPlace.Start();
            Assert.False(await nodeKeyListUpdater_Later.CheckAsync());
            Assert.Equal(7, nodeKeyListUpdater_Later.PackageKeyList?.Serial);

            keyListPlace.HttpStatusCode = HttpStatusCode.OK;
            keyListPlace.Answer = keyListPlace.Signed(8, "server-2");
            Assert.True(await nodeKeyListUpdater_Later.CheckAsync());
            Assert.Equal("server-2", Assert.Single(nodeKeyListUpdater_Later.PackageKeyList!.ServerKeys!).KeyId);
        }

        /// <summary>
        /// A lower serial is refused although its signature is right: in the same run, after a restart, and after the stored list expired.
        /// </summary>
        [Fact]
        public async Task NodeKeyListUpdater_RefusesALowerSerial()
        {
            using KeyListPlace keyListPlace = new();
            keyListPlace.Answer = keyListPlace.Signed(7);
            using NodeKeyListUpdater nodeKeyListUpdater = keyListPlace.Start();
            Assert.True(await nodeKeyListUpdater.CheckAsync());
            string text = File.ReadAllText(keyListPlace.FilePath);

            keyListPlace.Answer = keyListPlace.Signed(6, "stolen", 200);
            Assert.False(await nodeKeyListUpdater.CheckAsync());
            Assert.Equal(7, nodeKeyListUpdater.PackageKeyList?.Serial);

            using NodeKeyListUpdater nodeKeyListUpdater_Restarted = keyListPlace.Start();
            Assert.False(await nodeKeyListUpdater_Restarted.CheckAsync());
            Assert.Equal(7, nodeKeyListUpdater_Restarted.PackageKeyList?.Serial);

            keyListPlace.Now = keyListPlace.Now.AddDays(91);
            Assert.Null(nodeKeyListUpdater_Restarted.PackageKeyList);
            using NodeKeyListUpdater nodeKeyListUpdater_Expired = keyListPlace.Start();
            Assert.False(await nodeKeyListUpdater_Expired.CheckAsync());
            Assert.Equal((7, null), (nodeKeyListUpdater_Expired.Serial, nodeKeyListUpdater_Expired.PackageKeyList));
            Assert.Equal(text, File.ReadAllText(keyListPlace.FilePath));
        }

        /// <summary>
        /// What is no list: refused from the server and ignored in the file, and a right one takes its place.
        /// </summary>
        /// <param name="kind">What is wrong.</param>
        [Theory]
        [InlineData("another key")]
        [InlineData("another purpose")]
        [InlineData("expired")]
        [InlineData("no serial")]
        [InlineData("changed")]
        [InlineData("not JSON")]
        [InlineData("empty")]
        [InlineData("wrong types")]
        public async Task NodeKeyListUpdater_RefusesWhatIsNoList(string kind)
        {
            using KeyListPlace keyListPlace = new();
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string text = kind switch
            {
                "another key" => keyListPlace.Signed(3, eCDsa: eCDsa),
                "another purpose" => keyListPlace.Signed(3, purpose: "digi-node-release"),
                "expired" => keyListPlace.Signed(3, days: -1),
                "no serial" => keyListPlace.Signed(0),
                "changed" => Core.Convert.ToSystem_String(new NodeSignedContent(new NodeSignedContent((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(keyListPlace.Signed(4))!).Content, new NodeSignedContent((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(keyListPlace.Signed(3))!).Signature))!,
                "not JSON" => "<html>",
                "empty" => string.Empty,
                _ => "{\"Content\":5,\"Signature\":\"x\"}",
            };

            keyListPlace.Answer = text;
            using NodeKeyListUpdater nodeKeyListUpdater = keyListPlace.Start();
            Assert.False(await nodeKeyListUpdater.CheckAsync());
            Assert.Null(nodeKeyListUpdater.PackageKeyList);
            Assert.False(File.Exists(keyListPlace.FilePath));

            File.WriteAllText(keyListPlace.FilePath, text);
            keyListPlace.Answer = null;
            using NodeKeyListUpdater nodeKeyListUpdater_Stored = keyListPlace.Start();
            Assert.True(await nodeKeyListUpdater_Stored.CheckAsync());
            Assert.Null(nodeKeyListUpdater_Stored.PackageKeyList);

            keyListPlace.Answer = keyListPlace.Signed(5);
            Assert.True(await nodeKeyListUpdater_Stored.CheckAsync());
            Assert.Equal(5, nodeKeyListUpdater_Stored.PackageKeyList?.Serial);
        }

        /// <summary>
        /// While the stored file cannot be read no list is taken, because its serial is not known; a list that cannot be stored counts at once and is stored later.
        /// </summary>
        [Fact]
        public async Task NodeKeyListUpdater_LockedFile()
        {
            using KeyListPlace keyListPlace = new();
            File.WriteAllText(keyListPlace.FilePath, keyListPlace.Signed(7));
            keyListPlace.Answer = keyListPlace.Signed(8);
            using NodeKeyListUpdater nodeKeyListUpdater = keyListPlace.Start();

            using (new FileStream(keyListPlace.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.False(await nodeKeyListUpdater.CheckAsync());
                Assert.Equal((0, 0), (nodeKeyListUpdater.Serial, keyListPlace.Requests));
            }

            using (new FileStream(keyListPlace.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(await nodeKeyListUpdater.CheckAsync());
                Assert.Equal(8, nodeKeyListUpdater.PackageKeyList?.Serial);
            }

            Assert.True(await nodeKeyListUpdater.CheckAsync());
            keyListPlace.Answer = null;
            using NodeKeyListUpdater nodeKeyListUpdater_Later = keyListPlace.Start();
            Assert.True(await nodeKeyListUpdater_Later.CheckAsync());
            Assert.Equal(8, nodeKeyListUpdater_Later.Serial);
        }

        /// <summary>
        /// The list is fetched at the start and once for each higher serial of the heartbeat, again until the server has it; the same or a lower serial asks for nothing, and a version without a release key asks never.
        /// </summary>
        [Fact]
        public async Task NodeKeyListUpdater_FetchesForAHigherSerial()
        {
            using KeyListPlace keyListPlace = new();
            keyListPlace.Answer = keyListPlace.Signed(7);
            string text = keyListPlace.Signed(8);
            int delays = 0;
            using CancellationTokenSource cancellationTokenSource = new();
            using NodeKeyListUpdater nodeKeyListUpdater = keyListPlace.Start((_, _) =>
            {
                // The new list arrives on the server after the second failure.
                if (++delays == 2)
                {
                    keyListPlace.Answer = text;
                }

                return Task.CompletedTask;
            });

            Task task = nodeKeyListUpdater.RunAsync(cancellationTokenSource.Token);
            Assert.True(await UntilAsync(() => nodeKeyListUpdater.Serial == 7));

            nodeKeyListUpdater.Request(7);
            nodeKeyListUpdater.Request(3);
            await Task.Delay(50);
            Assert.Equal((1, 0), (keyListPlace.Requests, delays));

            nodeKeyListUpdater.Request(8);
            nodeKeyListUpdater.Request(8);
            Assert.True(await UntilAsync(() => nodeKeyListUpdater.Serial == 8));
            await Task.Delay(50);
            Assert.Equal((4, 2), (keyListPlace.Requests, delays));

            await cancellationTokenSource.CancelAsync();
            await task;

            using NodeKeyListUpdater nodeKeyListUpdater_NoKey = keyListPlace.Start(hasKey: false);
            await nodeKeyListUpdater_NoKey.RunAsync(CancellationToken.None);
            Assert.Equal(4, keyListPlace.Requests);

            static async Task<bool> UntilAsync(Func<bool> func)
            {
                for (int i = 0; i < 300 && !func(); i++)
                {
                    await Task.Delay(10);
                }

                return func();
            }
        }
    }
}
