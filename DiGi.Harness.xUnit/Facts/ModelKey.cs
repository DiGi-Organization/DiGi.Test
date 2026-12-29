using DiGi.Harness.Classes;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        private const string Account_ModelKey = "owner@example.test";

        private const string Key_ModelKey = "sk-test-0123456789abcdef-Zażółć-x7Qa";

        private const string Service_ModelKey = "anthropic";

        private static readonly Guid Id_ModelKey = new("6f9619ff-8b86-d011-b42d-00c04fc964ff");

        private static string Base64_ModelKeySecret(byte value)
        {
            byte[] bytes = new byte[Constants.ModelKey.SecretByteCount];
            Array.Fill(bytes, value);

            return System.Convert.ToBase64String(bytes);
        }

        private static ModelKeySecrets ModelKeySecrets_Test(params int[] versions)
        {
            List<ModelKeySecret> modelKeySecrets = [];
            foreach (int version in versions)
            {
                modelKeySecrets.Add(new ModelKeySecret(version, Base64_ModelKeySecret((byte)version)));
            }

            return new ModelKeySecrets(modelKeySecrets);
        }

        private static string Path_ModelKeys(string fileName, string content)
        {
            string? directory = Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly());
            Assert.NotNull(directory);

            string path = Path.Combine(directory!, fileName);
            File.WriteAllText(path, content);

            return path;
        }

        private static string Json_ModelKeys(int version, string secret)
        {
            return "{ \"Secrets\": [ { \"Version\": " + version.ToString(CultureInfo.InvariantCulture) + ", \"Secret\": \"" + secret + "\" } ] }";
        }

        /// <summary>
        /// Tests the <see cref="ModelKeySecret"/> and <see cref="ModelKeySecrets"/> constructors, JSON round trip and copy constructors.
        /// </summary>
        [Fact]
        public void ModelKey_Serialization()
        {
            ModelKeySecret modelKeySecret = new(3, Base64_ModelKeySecret(3));
            ModelKeySecrets modelKeySecrets = ModelKeySecrets_Test(1, 2);

            Core.xUnit.Query.SerializationCheck(modelKeySecret);
            Core.xUnit.Query.SerializationCheck(modelKeySecrets);

            ModelKeySecret modelKeySecret_Copy = new(modelKeySecret);
            Assert.Equal(3, modelKeySecret_Copy.Version);
            Assert.Equal(Base64_ModelKeySecret(3), modelKeySecret_Copy.Secret);

            ModelKeySecrets modelKeySecrets_Copy = new(modelKeySecrets);
            Assert.Equal(2, modelKeySecrets_Copy.Secrets?.Count);
            Assert.Equal(2, modelKeySecrets_Copy.Secrets![1].Version);
            Assert.Equal(Base64_ModelKeySecret(2), modelKeySecrets_Copy.Secrets[1].Secret);
            Assert.NotSame(modelKeySecrets.Secrets![0], modelKeySecrets_Copy.Secrets[0]);

            string? json = Core.Convert.ToSystem_String(modelKeySecrets);
            ModelKeySecrets? modelKeySecrets_Json = Core.Convert.ToDiGi<ModelKeySecrets>(json)?.FirstOrDefault();
            Assert.Equal(Base64_ModelKeySecret(1), modelKeySecrets_Json?.Secrets?[0].Secret);
        }

        /// <summary>
        /// Tests <see cref="Query.ModelKeyAssociatedData(string?, Guid, string?)"/>: the exact bytes, the same under <c>pl-PL</c>, and null for a part that is missing, blank or holds a control character.
        /// </summary>
        [Fact]
        public void ModelKeyAssociatedData()
        {
            byte[] bytes_Expected = Encoding.UTF8.GetBytes("digi-model-key/1\nowner@example.test\n6f9619ff-8b86-d011-b42d-00c04fc964ff\nanthropic");

            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                foreach (string cultureName in new[] { "en-GB", "pl-PL", "tr-TR" })
                {
                    CultureInfo.CurrentCulture = new CultureInfo(cultureName);

                    Assert.Equal(bytes_Expected, Query.ModelKeyAssociatedData(Account_ModelKey, Id_ModelKey, Service_ModelKey));
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }

            Assert.Null(Query.ModelKeyAssociatedData(null, Id_ModelKey, Service_ModelKey));
            Assert.Null(Query.ModelKeyAssociatedData("  ", Id_ModelKey, Service_ModelKey));
            Assert.Null(Query.ModelKeyAssociatedData("owner@example.test\nx", Id_ModelKey, Service_ModelKey));
            Assert.Null(Query.ModelKeyAssociatedData(Account_ModelKey, Guid.Empty, Service_ModelKey));
            Assert.Null(Query.ModelKeyAssociatedData(Account_ModelKey, Id_ModelKey, null));
            Assert.Null(Query.ModelKeyAssociatedData(Account_ModelKey, Id_ModelKey, ""));
            Assert.Null(Query.ModelKeyAssociatedData(Account_ModelKey, Id_ModelKey, "anthropic\r"));
        }

        /// <summary>
        /// Tests <see cref="Create.ModelKeySecrets(string?)"/> with an explicit path: a hand-written file without <c>_type</c>, and the fail-closed answer for a missing, broken or unusable one.
        /// </summary>
        [Fact]
        public void Create_ModelKeySecrets()
        {
            string path = Path_ModelKeys("ModelKeys_Valid.json", "{ \"Secrets\": [ { \"Version\": 1, \"Secret\": \"" + Base64_ModelKeySecret(1) + "\" }, { \"Version\": 32767, \"Secret\": \"" + Base64_ModelKeySecret(2) + "\" } ] }");

            ModelKeySecrets? modelKeySecrets = Create.ModelKeySecrets(path);
            Assert.NotNull(modelKeySecrets);
            Assert.Equal(2, modelKeySecrets!.Secrets?.Count);
            Assert.Equal(32767, modelKeySecrets.Secrets![1].Version);
            Assert.Equal(Base64_ModelKeySecret(2), modelKeySecrets.Secrets[1].Secret);

            string secret = Base64_ModelKeySecret(1);
            string[] contents =
            [
                "{ not json",
                "[]",
                "{}",
                "{ \"Secrets\": [] }",
                "{ \"Secrets\": [ null ] }",
                Json_ModelKeys(0, secret),
                Json_ModelKeys(32768, secret),
                Json_ModelKeys(1, ""),
                Json_ModelKeys(1, "not base64"),
                Json_ModelKeys(1, System.Convert.ToBase64String(new byte[16])),
                Json_ModelKeys(1, System.Convert.ToBase64String(new byte[48])),
                "{ \"Secrets\": [ { \"Version\": 1, \"Secret\": \"" + secret + "\" }, { \"Version\": 1, \"Secret\": \"" + secret + "\" } ] }",
                "{ \"Secrets\": [ { \"Version\": \"one\", \"Secret\": \"" + secret + "\" } ] }",
            ];

            for (int i = 0; i < contents.Length; i++)
            {
                string path_Invalid = Path_ModelKeys("ModelKeys_Invalid_" + i.ToString(CultureInfo.InvariantCulture) + ".json", contents[i]);
                Assert.True(Create.ModelKeySecrets(path_Invalid) is null, contents[i]);
            }

            Assert.Null(Create.ModelKeySecrets(path + ".missing"));
        }

        /// <summary>
        /// Tests where <see cref="Create.ModelKeySecrets(string?)"/> reads without a path: the file the environment variable names, and only it; without the variable, the application directory.
        /// </summary>
        [Fact]
        public void Create_ModelKeySecrets_DefaultLocations()
        {
            string path_Named = Path_ModelKeys("ModelKeys_Named.json", Json_ModelKeys(7, Base64_ModelKeySecret(7)));
            string path_Base = Path.Combine(AppContext.BaseDirectory, Constants.FileName.ModelKeys);
            Assert.False(File.Exists(path_Base));

            string? value = Environment.GetEnvironmentVariable(Constants.ModelKey.EnvironmentVariableName);
            try
            {
                File.WriteAllText(path_Base, Json_ModelKeys(5, Base64_ModelKeySecret(5)));

                Environment.SetEnvironmentVariable(Constants.ModelKey.EnvironmentVariableName, null);
                Assert.Equal(5, Create.ModelKeySecrets()?.Secrets?[0].Version);

                Environment.SetEnvironmentVariable(Constants.ModelKey.EnvironmentVariableName, path_Named);
                Assert.Equal(7, Create.ModelKeySecrets()?.Secrets?[0].Version);

                // A named file that is missing is not replaced by the one beside the application.
                Environment.SetEnvironmentVariable(Constants.ModelKey.EnvironmentVariableName, path_Named + ".missing");
                Assert.Null(Create.ModelKeySecrets());

                // An explicit path wins over the variable.
                Assert.Equal(7, Create.ModelKeySecrets(path_Named)?.Secrets?[0].Version);
            }
            finally
            {
                Environment.SetEnvironmentVariable(Constants.ModelKey.EnvironmentVariableName, value);
                File.Delete(path_Base);
            }
        }

        /// <summary>
        /// Tests the stored form of <see cref="Create.EncryptedModelKey(ModelKeySecrets?, string?, string?, Guid, string?)"/> against AES-GCM used directly: the newest secret, a 12-byte nonce, the tag after the ciphertext and the associated data.
        /// </summary>
        [Fact]
        public void EncryptedModelKey_Layout()
        {
            ModelKeySecrets modelKeySecrets = ModelKeySecrets_Test(2, 1);

            EncryptedModelKey? encryptedModelKey = modelKeySecrets.EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            Assert.NotNull(encryptedModelKey);
            Assert.Equal(2, encryptedModelKey!.Version);

            byte[] bytes_Nonce = System.Convert.FromBase64String(encryptedModelKey.Nonce);
            byte[] bytes_Encrypted = System.Convert.FromBase64String(encryptedModelKey.Encrypted);
            int count = Encoding.UTF8.GetByteCount(Key_ModelKey);
            Assert.Equal(Constants.ModelKey.NonceByteCount, bytes_Nonce.Length);
            Assert.Equal(count + Constants.ModelKey.TagByteCount, bytes_Encrypted.Length);

            byte[] bytes_Key = new byte[count];
            using AesGcm aesGcm = new(System.Convert.FromBase64String(Base64_ModelKeySecret(2)), Constants.ModelKey.TagByteCount);
            aesGcm.Decrypt(bytes_Nonce, bytes_Encrypted.AsSpan(0, count), bytes_Encrypted.AsSpan(count), bytes_Key, Encoding.UTF8.GetBytes("digi-model-key/1\nowner@example.test\n6f9619ff-8b86-d011-b42d-00c04fc964ff\nanthropic"));
            Assert.Equal(Key_ModelKey, Encoding.UTF8.GetString(bytes_Key));

            EncryptedModelKey? encryptedModelKey_Second = modelKeySecrets.EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            Assert.NotEqual(encryptedModelKey.Nonce, encryptedModelKey_Second?.Nonce);
            Assert.NotEqual(encryptedModelKey.Encrypted, encryptedModelKey_Second?.Encrypted);
        }

        /// <summary>
        /// Tests that <see cref="Create.EncryptedModelKey(ModelKeySecrets?, string?, string?, Guid, string?)"/> answers null when nothing can be sealed.
        /// </summary>
        [Fact]
        public void EncryptedModelKey_Refused()
        {
            ModelKeySecrets modelKeySecrets = ModelKeySecrets_Test(1);
            ModelKeySecrets? modelKeySecrets_Null = null;

            Assert.Null(modelKeySecrets_Null.EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, Service_ModelKey));
            Assert.Null(ModelKeySecrets_Test().EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, Service_ModelKey));
            Assert.Null(new ModelKeySecrets([new ModelKeySecret(1, "not base64")]).EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, Service_ModelKey));
            Assert.Null(new ModelKeySecrets([new ModelKeySecret(1, System.Convert.ToBase64String(new byte[16]))]).EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, Service_ModelKey));
            Assert.Null(modelKeySecrets.EncryptedModelKey(null, Account_ModelKey, Id_ModelKey, Service_ModelKey));
            Assert.Null(modelKeySecrets.EncryptedModelKey("", Account_ModelKey, Id_ModelKey, Service_ModelKey));
            Assert.Null(modelKeySecrets.EncryptedModelKey(Key_ModelKey, null, Id_ModelKey, Service_ModelKey));
            Assert.Null(modelKeySecrets.EncryptedModelKey(Key_ModelKey, Account_ModelKey, Guid.Empty, Service_ModelKey));
            Assert.Null(modelKeySecrets.EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, "a\nb"));
        }

        /// <summary>
        /// Tests that <see cref="Query.TryDecryptModelKey"/> opens what was sealed, also with an older secret number after a newer one was added.
        /// </summary>
        [Fact]
        public void TryDecryptModelKey_RoundTrip()
        {
            ModelKeySecrets modelKeySecrets_Old = ModelKeySecrets_Test(1);
            EncryptedModelKey? encryptedModelKey = modelKeySecrets_Old.EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            Assert.NotNull(encryptedModelKey);

            foreach (ModelKeySecrets modelKeySecrets in new[] { modelKeySecrets_Old, ModelKeySecrets_Test(1, 2) })
            {
                Assert.True(modelKeySecrets.TryDecryptModelKey(encryptedModelKey!.Encrypted, encryptedModelKey.Nonce, encryptedModelKey.Version, Account_ModelKey, Id_ModelKey, Service_ModelKey, out string? key));
                Assert.Equal(Key_ModelKey, key);
            }
        }

        /// <summary>
        /// Tests that <see cref="Query.TryDecryptModelKey"/> answers false, with no key, for a changed byte, another account, connection, service or secret, and for values of the wrong shape.
        /// </summary>
        [Fact]
        public void TryDecryptModelKey_NotOpened()
        {
            ModelKeySecrets modelKeySecrets = ModelKeySecrets_Test(1);
            EncryptedModelKey? encryptedModelKey = modelKeySecrets.EncryptedModelKey(Key_ModelKey, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            Assert.NotNull(encryptedModelKey);

            string encrypted = encryptedModelKey!.Encrypted;
            string nonce = encryptedModelKey.Nonce;

            static string Changed(string value, int index)
            {
                byte[] bytes = System.Convert.FromBase64String(value);
                bytes[index < 0 ? bytes.Length + index : index] ^= 1;

                return System.Convert.ToBase64String(bytes);
            }

            void NotOpened(ModelKeySecrets? modelKeySecrets_Temp, string? encrypted_Temp, string? nonce_Temp, int version, string? account, Guid id, string? service)
            {
                Assert.False(modelKeySecrets_Temp.TryDecryptModelKey(encrypted_Temp, nonce_Temp, version, account, id, service, out string? key));
                Assert.Null(key);
            }

            NotOpened(modelKeySecrets, Changed(encrypted, 0), nonce, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, Changed(encrypted, -1), nonce, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, encrypted, Changed(nonce, 0), 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, encrypted, nonce, 1, "Owner@example.test", Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, encrypted, nonce, 1, Account_ModelKey, new Guid("00000000-0000-0000-0000-000000000001"), Service_ModelKey);
            NotOpened(modelKeySecrets, encrypted, nonce, 1, Account_ModelKey, Id_ModelKey, "openai");
            NotOpened(modelKeySecrets, encrypted, nonce, 2, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(ModelKeySecrets_Test(2), encrypted, nonce, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(new ModelKeySecrets([new ModelKeySecret(1, Base64_ModelKeySecret(9))]), encrypted, nonce, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(null, encrypted, nonce, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, null, nonce, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, "not base64", nonce, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, System.Convert.ToBase64String(new byte[Constants.ModelKey.TagByteCount]), nonce, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, encrypted, null, 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, encrypted, System.Convert.ToBase64String(new byte[16]), 1, Account_ModelKey, Id_ModelKey, Service_ModelKey);
            NotOpened(modelKeySecrets, encrypted, nonce, 1, null, Id_ModelKey, Service_ModelKey);
        }
    }
}
