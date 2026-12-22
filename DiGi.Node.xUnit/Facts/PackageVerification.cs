using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        private static readonly byte[] fileBytes = Encoding.UTF8.GetBytes("assembly");

        private static readonly ECDsa releaseKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        private static readonly ECDsa serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        /// <summary>
        /// Gets the changes of a valid system package that each break one rule, with a part of the expected message.
        /// </summary>
        public static TheoryData<string, string> BrokenManifests => new()
        {
            { "Sandbox=", "sandbox" },
            { "Sandbox=0", "sandbox" },
            { "Sandbox=7", "sandbox" },
            { "Capabilities=[\"gpu\"]", "Lpac" },
            { "Requirements.Minimum.Gpu=true", "without the gpu" },
            { "Kind=0", "kind" },
            { "Name=\" \"", "name or version" },
            { "Limits.MemoryMiB=", "limit is missing" },
            { "Limits.WallClockMinutes=", "limit is missing" },
            { "Limits.WallClockMinutes=0", "limit is missing" },
            { "Limits=", "limit is missing" },
            { "Limits.OutputMiB=", "output limit" },
            { "Limits.MemoryMaxMiB=1", "raised memory" },
            { "Resources.Processes=0", "resources" },
            { "Resources.Processes=2", "Lpac" },
            { "EntryPoint=", "entry point" },
            { "EntryPoint.Assembly=\"Other.dll\"", "entry point" },
            { "Files.0.Sha256=\"00\"", "SHA-256" },
            { "Files.0.Size=-1", "SHA-256" },
            { "RuntimeApi=0", "runtime API" },
            { "RuntimeApi=2", "runtime API" },
            { "Capabilities=[\"network.any\"]", "capability" },
            { "Capabilities=[\"gis.write.solar\"]", "capability" },
            { "Trust=2", "trust level" },
        };

        /// <summary>
        /// Verifies that a valid package passes for both trust levels.
        /// </summary>
        /// <param name="packageTrust">The trust level.</param>
        [Theory]
        [InlineData(PackageTrust.System)]
        [InlineData(PackageTrust.User)]
        public void PackageVerificationResult_Valid(PackageTrust packageTrust)
        {
            PackageVerificationResult packageVerificationResult = Verify(Manifest($"Trust={(int)packageTrust}"), packageTrust == PackageTrust.User);

            Assert.Null(packageVerificationResult.Message);
            Assert.True(packageVerificationResult.Verified);
            Assert.Equal(NodeJobReason.Undefined, packageVerificationResult.Reason);
            Assert.Equal("digi.test", packageVerificationResult.PackageManifest!.Name);
        }

        /// <summary>
        /// Verifies that a correctly signed package that breaks one rule of its manifest is refused for that rule.
        /// </summary>
        /// <param name="change">The change of the valid manifest.</param>
        /// <param name="message">A part of the expected message.</param>
        [Theory]
        [MemberData(nameof(BrokenManifests))]
        public void PackageVerificationResult_BrokenManifest(string change, string message)
        {
            AssertRejected(Verify(Manifest(change), false), message);
        }

        /// <summary>
        /// Verifies the wall-clock ceiling of each trust level: a system package may ask for 720 minutes and a user package for 60, and one minute more refuses the package.
        /// </summary>
        /// <param name="packageTrust">The trust level.</param>
        /// <param name="wallClockMinutes">The wall-clock limit of the manifest.</param>
        /// <param name="accepted">Whether the package passes.</param>
        [Theory]
        [InlineData(PackageTrust.System, 720, true)]
        [InlineData(PackageTrust.System, 721, false)]
        [InlineData(PackageTrust.User, 60, true)]
        [InlineData(PackageTrust.User, 61, false)]
        public void PackageVerificationResult_WallClockCeiling(PackageTrust packageTrust, int wallClockMinutes, bool accepted)
        {
            PackageVerificationResult packageVerificationResult = Verify(Manifest($"Trust={(int)packageTrust}", $"Limits.WallClockMinutes={wallClockMinutes}"), packageTrust == PackageTrust.User);

            if (accepted)
            {
                Assert.Null(packageVerificationResult.Message);
                Assert.True(packageVerificationResult.Verified);
            }
            else
            {
                AssertRejected(packageVerificationResult, "wall-clock");
            }
        }

        /// <summary>
        /// Verifies that a user package may not ask for what only a system package may.
        /// </summary>
        [Fact]
        public void PackageVerificationResult_UserCeiling()
        {
            AssertRejected(Verify(Manifest("Trust=2", "Capabilities=[\"process.spawn\"]"), true), "capability");
            AssertRejected(Verify(Manifest("Trust=2", "Limits.MemoryMaxMiB=8192"), true), "raised memory");
            AssertRejected(Verify(Manifest("Trust=1"), true), "trust level");
            Assert.True(Verify(Manifest("Capabilities=[\"process.spawn\"]", "Limits.MemoryMaxMiB=8192"), false).Verified);
            Assert.True(Verify(Manifest("Capabilities=[\"gpu\"]", "Sandbox=1", "Requirements.Minimum.Gpu=true"), false).Verified);
            Assert.True(Verify(Manifest("Sandbox=1", "Resources.Processes=8"), false).Verified);
        }

        /// <summary>
        /// Verifies every rule of a file path, and that each bad one refuses the package.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <param name="expected">The expected answer.</param>
        [Theory]
        [InlineData("lib/DiGi.Core.dll", true)]
        [InlineData("runtimes/win-x64/native/a.dll", true)]
        [InlineData("tool/energyplus.exe", true)]
        [InlineData("lib/console.dll", true)]
        [InlineData("lib/com10.dll", true)]
        [InlineData("lib", false)]
        [InlineData("lib/", false)]
        [InlineData("Lib/a.dll", false)]
        [InlineData("a.dll", false)]
        [InlineData("manifest.json", false)]
        [InlineData("/lib/a.dll", false)]
        [InlineData("lib/../a.dll", false)]
        [InlineData("lib/./a.dll", false)]
        [InlineData("lib//a.dll", false)]
        [InlineData("lib\\a.dll", false)]
        [InlineData("lib/a\\..\\b.dll", false)]
        [InlineData("C:/lib/a.dll", false)]
        [InlineData("lib/a.dll:stream", false)]
        [InlineData("lib/a\u0001.dll", false)]
        [InlineData("lib/a.dll.", false)]
        [InlineData("lib/a.dll ", false)]
        [InlineData("lib/con", false)]
        [InlineData("lib/NUL.txt", false)]
        [InlineData("lib/nul .txt", false)]
        [InlineData("lib/nul.tar.gz", false)]
        [InlineData("lib/com1/a.dll", false)]
        [InlineData("lib/LPT9.dll", false)]
        [InlineData("lib/com\u00B9.dll", false)]
        [InlineData("lib/CONIN$", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsPackagePathValid_Cases(string? path, bool expected)
        {
            Assert.Equal(expected, Query.IsPackagePathValid(path));

            if (!expected && path is not null)
            {
                AssertRejected(Verify(Manifest($"Files.0.Path={JsonValue.Create(path)!.ToJsonString()}"), false), "path");
            }
        }

        /// <summary>
        /// Verifies that two paths that differ only in case are refused.
        /// </summary>
        [Fact]
        public void PackageVerificationResult_PathsDifferOnlyInCase()
        {
            JsonObject jsonObject = Manifest().ToJsonObject()!;
            JsonArray jsonArray = jsonObject["Files"]!.AsArray();
            JsonNode jsonNode = jsonArray[0]!.DeepClone();
            jsonNode["Path"] = "lib/A.DLL";
            jsonArray.Add(jsonNode);

            AssertRejected(Verify(new PackageManifest(jsonObject), false), "only in case");
        }

        /// <summary>
        /// Verifies that everything that is wrong with the signature or its key refuses the package.
        /// </summary>
        [Fact]
        public void PackageVerificationResult_Signature()
        {
            byte[] bytes = Manifest().ToSystem_Bytes()!;
            byte[] signature = releaseKey.SignData(bytes, HashAlgorithmName.SHA256);
            PackageSignature packageSignature = Signature(signature);
            Assert.Equal(64, signature.Length);
            Assert.True(Verify(bytes, packageSignature).Verified);

            byte[] signature_Tampered = [.. signature];
            signature_Tampered[10] ^= 1;
            byte[] bytes_Tampered = [.. bytes];
            bytes_Tampered[^3] ^= 1;

            List<(byte[]? Bytes, PackageSignature? PackageSignature)> cases =
            [
                (bytes, null),
                (null, packageSignature),
                (bytes, Signature(signature, nodeSignatureAlgorithm: NodeSignatureAlgorithm.Undefined)),
                (bytes, Signature(signature, nodeSignatureAlgorithm: (NodeSignatureAlgorithm)2)),
                (bytes, Signature(releaseKey.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))),
                (bytes, Signature(signature[..63])),
                (bytes, Signature([.. signature, 0])),
                (bytes, Signature([])),
                (bytes, Signature(new byte[64])),
                (bytes, Signature(signature_Tampered)),
                (bytes_Tampered, packageSignature),
                (bytes, Signature(signature, "unknown")),
                (bytes, Signature(signature, null)),
                (bytes, Signature(signature, "server")),
                (bytes, new PackageSignature(NodeSignatureAlgorithm.EcdsaP256Sha256, "release", "not base64")),
            ];

            Assert.All(cases, x => AssertRejected(Verify(x.Bytes, x.PackageSignature), "signature"));
        }

        /// <summary>
        /// Verifies that only a usable key of a valid list counts: a point outside the curve, another curve, damaged text and an expired or endless list are refused and throw nothing.
        /// </summary>
        [Fact]
        public void PackageVerificationResult_Keys()
        {
            PackageManifest packageManifest = Manifest("Trust=2");
            byte[] bytes = packageManifest.ToSystem_Bytes()!;
            PackageSignature packageSignature = Signature(serverKey.SignData(bytes, HashAlgorithmName.SHA256), "server");

            PackageVerificationResult verify(PackageKeyList? packageKeyList) => Query.PackageVerificationResult(bytes, packageSignature, Package(bytes), [], packageKeyList, 1, now);
            PackageKeyList list(string? publicKey, DateTimeOffset? validUntil) => new(1, null, validUntil, [new PackageKey("server", publicKey)]);
            string publicKey = System.Convert.ToBase64String(serverKey.ExportSubjectPublicKeyInfo());

            Assert.True(verify(list(publicKey, now)).Verified);

            byte[] offCurve = serverKey.ExportSubjectPublicKeyInfo();
            offCurve[^1] ^= 1;
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP384);

            AssertRejected(verify(list(publicKey, now.AddTicks(-1))), "signature");
            AssertRejected(verify(list(publicKey, null)), "signature");
            AssertRejected(verify(null), "signature");
            AssertRejected(verify(list(System.Convert.ToBase64String(offCurve), now)), "signature");
            AssertRejected(verify(list(System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()), now)), "signature");
            AssertRejected(verify(list("damaged", now)), "signature");
            AssertRejected(verify(list(null, now)), "signature");
        }

        /// <summary>
        /// Verifies that a signed manifest that is not its own canonical form is refused, whatever the difference.
        /// </summary>
        [Fact]
        public void PackageVerificationResult_NotCanonical()
        {
            string text = Encoding.UTF8.GetString(Manifest().ToSystem_Bytes()!);

            string[] cases =
            [
                " " + text,
                text + "\n",
                "\uFEFF" + text,
                text.Replace(":", ": ", StringComparison.Ordinal),
                text.Replace("\"RuntimeApi\":1", "\"RuntimeApi\":1.0", StringComparison.Ordinal),
                text.Replace("\"RuntimeApi\":1", "\"RuntimeApi\":1,\"RuntimeApi\":1", StringComparison.Ordinal),
                text.Replace("\"RuntimeApi\":1", "\"RuntimeApi\":1,\"RuntimeUnknown\":1", StringComparison.Ordinal),
                text.Replace("digi.test", "digi\\u002etest", StringComparison.Ordinal),
                text.Replace("\"Name\":\"digi.test\",", string.Empty, StringComparison.Ordinal).Replace("{\"Capab", "{\"Name\":\"digi.test\",\"Capab", StringComparison.Ordinal),
                text[..^1],
                "[" + text + "]",
                "null",
                "{}",
                "\"text\"",
                string.Empty,
            ];

            Assert.All(cases, x =>
            {
                Assert.NotEqual(text, x);
                byte[] bytes = Encoding.UTF8.GetBytes(x);
                AssertRejected(Verify(bytes, Signature(releaseKey.SignData(bytes, HashAlgorithmName.SHA256))), "canonical");
            });
        }

        /// <summary>
        /// Verifies that the files of the package must be exactly the listed ones.
        /// </summary>
        [Fact]
        public void PackageVerificationResult_Files()
        {
            byte[] bytes = Manifest().ToSystem_Bytes()!;
            PackageSignature packageSignature = Signature(releaseKey.SignData(bytes, HashAlgorithmName.SHA256));
            (string, byte[]) manifest = ("manifest.json", bytes);
            (string, byte[]) file = ("lib/a.dll", fileBytes);

            PackageVerificationResult verify(Stream? stream) => Query.PackageVerificationResult(bytes, packageSignature, stream, ReleaseKeys(), null, 1, now);

            Assert.True(verify(Zip(file, manifest)).Verified);

            AssertRejected(verify(Zip(manifest, file, ("lib/b.dll", fileBytes))), "does not list");
            AssertRejected(verify(Zip(manifest, file, ("../b.dll", fileBytes))), "does not list");
            AssertRejected(verify(Zip(manifest, file, file)), "does not list");
            AssertRejected(verify(Zip(manifest, manifest, file)), "does not list");
            AssertRejected(verify(Zip(manifest, ("lib/A.dll", fileBytes))), "does not list");
            AssertRejected(verify(Zip(manifest, ("lib/a.dll", Encoding.UTF8.GetBytes("Assembly")))), "differs");
            AssertRejected(verify(Zip(manifest, ("lib/a.dll", new byte[10_000_000]))), "differs");
            AssertRejected(verify(Zip(manifest, ("lib/a.dll", []))), "differs");
            AssertRejected(verify(Zip(("manifest.json", [.. bytes, 32]), file)), "not the signed one");
            AssertRejected(verify(Zip(manifest)), "lacks");
            AssertRejected(verify(Zip(file)), "lacks");
            AssertRejected(verify(new MemoryStream([1, 2, 3])), "cannot be read");
            AssertRejected(verify(null), "missing");
        }

        /// <summary>
        /// Verifies the exact bytes of a manifest, also under another culture: they are what is signed, so any change here makes every signed package invalid.
        /// </summary>
        [Fact]
        public void Manifest_GoldenBytes()
        {
            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                foreach (string name in new string[] { "en-US", "pl-PL", "ar-SA" })
                {
                    CultureInfo.CurrentCulture = new CultureInfo(name);
                    byte[] bytes = Manifest("ParametersJson=\"{\\\"title\\\":\\\"Zażółć\\\\n<&+>\\\"}\\n\"").ToSystem_Bytes()!;

                    Assert.Equal(GoldenManifest, Encoding.UTF8.GetString(bytes));
                    Assert.Equal((byte)'{', bytes[0]);
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }

        /// <summary>
        /// Verifies that a value without a canonical form is refused and not written in some other way.
        /// </summary>
        [Fact]
        public void AppendCanonicalJson_Cases()
        {
            StringBuilder stringBuilder = new();
            Assert.True(stringBuilder.AppendCanonicalJson(JsonNode.Parse("{\"b\":[1,null,true,-5],\"a\":null,\"B\":\"\\t\\u2028\",\"\":{}}")));
            Assert.Equal("{\"\":{},\"B\":\"\\u0009\u2028\",\"b\":[1,null,true,-5]}", stringBuilder.ToString());

            Assert.False(new StringBuilder().AppendCanonicalJson(JsonNode.Parse("[1.5]")));
            Assert.False(new StringBuilder().AppendCanonicalJson(JsonNode.Parse("[99999999999999999999]")));
            Assert.False(new StringBuilder().AppendCanonicalJson(new JsonArray(JsonValue.Create("\uD800"))));
            Assert.False(((StringBuilder?)null).AppendCanonicalJson(null));
            Assert.Null(((PackageManifest?)null).ToSystem_Bytes());
        }

        private static void AssertRejected(PackageVerificationResult packageVerificationResult, string message)
        {
            Assert.Contains(message, packageVerificationResult.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(packageVerificationResult.Verified);
            Assert.Equal(NodeJobReason.PackageRejected, packageVerificationResult.Reason);
            Assert.Null(packageVerificationResult.PackageManifest);
        }

        private static PackageVerificationResult Verify(PackageManifest packageManifest, bool useServerKey)
        {
            byte[] bytes = packageManifest.ToSystem_Bytes()!;
            return Verify(bytes, Signature((useServerKey ? serverKey : releaseKey).SignData(bytes, HashAlgorithmName.SHA256), useServerKey ? "server" : "release"));
        }

        private static PackageVerificationResult Verify(byte[]? bytes, PackageSignature? packageSignature)
        {
            PackageKeyList packageKeyList = new(1, now, now.AddDays(90), [new PackageKey("server", System.Convert.ToBase64String(serverKey.ExportSubjectPublicKeyInfo()))]);
            return Query.PackageVerificationResult(bytes, packageSignature, Package(bytes ?? []), ReleaseKeys(), packageKeyList, 1, now);
        }

        private static PackageKey[] ReleaseKeys()
        {
            return [new PackageKey("release", System.Convert.ToBase64String(releaseKey.ExportSubjectPublicKeyInfo()))];
        }

        private static PackageSignature Signature(byte[] signature, string? keyId = "release", NodeSignatureAlgorithm nodeSignatureAlgorithm = NodeSignatureAlgorithm.EcdsaP256Sha256)
        {
            return new PackageSignature(nodeSignatureAlgorithm, keyId, System.Convert.ToBase64String(signature));
        }

        private static MemoryStream Package(byte[] bytes)
        {
            return Zip(("manifest.json", bytes), ("lib/a.dll", fileBytes));
        }

        private static MemoryStream Zip(params (string Name, byte[] Bytes)[] files)
        {
            MemoryStream result = new();
            using (ZipArchive zipArchive = new(result, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string name, byte[] bytes) in files)
                {
                    using Stream stream = zipArchive.CreateEntry(name).Open();
                    stream.Write(bytes);
                }
            }

            return result;
        }

        // A change is "Member.Member=JSON"; without a value the member is removed. A user package gets the user's wall-clock
        // ceiling unless a change sets the limit itself.
        private static PackageManifest Manifest(params string[] changes)
        {
            PackageManifest packageManifest = new(
                "digi.test",
                "1.0.0",
                PackageTrust.System,
                PackageKind.Step,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("a.dll", "A.Step"),
                ["gis.read"],
                NodeSandboxMode.Lpac,
                "{}",
                [new PackageFile("lib/a.dll", System.Convert.ToHexStringLower(SHA256.HashData(fileBytes)), fileBytes.Length)],
                new PackageExecution(true, true, 5, false),
                new PackageRequirements(new MachineRequirement(2, 4096, 2, null, null, null, null, null), null),
                new PackageResources(2, 0, 1),
                new PackageLimits(720, 4096, null, 16));

            JsonObject jsonObject = packageManifest.ToJsonObject()!;
            foreach (string change in changes)
            {
                int index = change.IndexOf('=', StringComparison.Ordinal);
                string[] names = change[..index].Split('.');
                JsonNode jsonNode = jsonObject;
                foreach (string name in names[..^1])
                {
                    jsonNode = jsonNode is JsonArray ? jsonNode[int.Parse(name, CultureInfo.InvariantCulture)]! : jsonNode[name]!;
                }

                string json = change[(index + 1)..];
                if (json.Length == 0)
                {
                    jsonNode.AsObject().Remove(names[^1]);
                }
                else
                {
                    jsonNode[names[^1]] = JsonNode.Parse(json);
                }
            }

            if (!changes.Any(x => x.StartsWith("Limits.WallClockMinutes", StringComparison.Ordinal)) && jsonObject["Trust"]?.GetValue<int>() == (int)PackageTrust.User && jsonObject["Limits"] is JsonObject jsonObject_Limits)
            {
                jsonObject_Limits["WallClockMinutes"] = 60;
            }

            return new PackageManifest(jsonObject);
        }
    }
}
