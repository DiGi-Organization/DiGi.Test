using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves the publishing of a system package at its route (06 §7): a package signed by a release key of <c>NodeAdmin.json</c> is stored under its SHA-256 with the manifest bytes exactly as they lay in the ZIP and answers its id; the same ZIP again answers the same id; another version of the name is a new package; the same name and version with other content answers 409. A signature of another key, of no configured key at all, over bytes that were changed after signing, a file that differs from its hash in the manifest, a path Windows would read as a device, a manifest of the trust level of a user, a body that is not Base64 and a body without a signature are each refused with 400 and store nothing.
        /// <para>The refusals need no database. The grant and the duplicates run when the test database of D12 is configured (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminPackagesController_Publish()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            using ECDsa eCDsa_Release = NewNodeKey();
            using ECDsa eCDsa_Other = NewNodeKey();
            PackageKey packageKey = new("release", System.Convert.ToBase64String(eCDsa_Release.ExportSubjectPublicKeyInfo()));

            // No release key is configured: nothing can be published, whoever signed it.
            await using (NodeWebAPIHost nodeWebAPIHost_NoKeys = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key)))
            {
                (byte[] zip, byte[] _, PackageSignature packageSignature) = OperatorPackage(eCDsa_Release, "operator.fact.nokeys", "1.0.0");
                using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost_NoKeys, "node/admin/packages", key, PublishBody(packageSignature, zip));
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, await NodeErrorCodeAsync(httpResponseMessage, HttpStatusCode.BadRequest));
            }

            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key, [packageKey]));

            // A signature of a key that is not a release key of this service.
            {
                (byte[] zip, byte[] _, PackageSignature packageSignature) = OperatorPackage(eCDsa_Other, "operator.fact.other", "1.0.0");
                using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature, zip));
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, await NodeErrorCodeAsync(httpResponseMessage, HttpStatusCode.BadRequest));
            }

            // The right key, but the manifest in the ZIP is not the bytes that were signed.
            {
                (byte[] _, byte[] bytes_Manifest, PackageSignature packageSignature) = OperatorPackage(eCDsa_Release, "operator.fact.changed", "1.0.0");
                byte[] zip = OperatorZip([.. bytes_Manifest, 32], "lib/a.dll", operatorFileBytes);
                using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature, zip));
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, await NodeErrorCodeAsync(httpResponseMessage, HttpStatusCode.BadRequest));
            }

            // A file that differs from its SHA-256 in the signed manifest, and a path that is a device name on Windows, and a manifest of the trust of a user.
            foreach ((string name, byte[] zip, PackageSignature packageSignature, string message) in new (string, byte[], PackageSignature, string)[]
            {
                OperatorRefusal(eCDsa_Release, "operator.fact.hash", "differs", fileBytes: [1, 2, 3]),
                OperatorRefusal(eCDsa_Release, "operator.fact.path", "path", path: "lib/con.dll"),
                OperatorRefusal(eCDsa_Release, "operator.fact.traversal", "path", path: "lib/../a.dll"),
                OperatorRefusal(eCDsa_Release, "operator.fact.user", "trust", packageTrust: PackageTrust.User),
                OperatorRefusal(eCDsa_Release, "server.fact", "steps of the server"),
                OperatorRefusal(eCDsa_Release, "operator.fact.wallclock", "wall-clock", wallClockMinutes: 721),
            })
            {
                using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature, zip));
                string text = await httpResponseMessage.Content.ReadAsStringAsync();
                Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.BadRequest, $"{name}: {(int)httpResponseMessage.StatusCode} {text}");
                NodeErrorResult? nodeErrorResult = Core.Convert.ToDiGi<NodeErrorResult>(text)?.FirstOrDefault();
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidRequest, nodeErrorResult?.Code);
                Assert.Contains(message, nodeErrorResult?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            }

            // A body that is no package at all.
            foreach (string body in new string[]
            {
                "{\"Signature\":{\"Algorithm\":1,\"KeyId\":\"release\",\"Value\":\"AA==\"},\"Content\":\"not base 64!\"}",
                "{\"Signature\":{\"Algorithm\":1,\"KeyId\":\"release\",\"Value\":\"AA==\"},\"Content\":\"AAAA\"}",
                "{\"Signature\":{\"Algorithm\":1,\"KeyId\":\"release\",\"Value\":\"AA==\"},\"Content\":5}",
                "{\"Signature\":{\"Algorithm\":1,\"KeyId\":\"release\",\"Value\":\"AA==\"}}",
                "{\"Content\":\"AAAA\"}",
                "{\"Signature\":5,\"Content\":\"AAAA\"}",
            })
            {
                using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, body);
                Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.BadRequest, $"{body}: {(int)httpResponseMessage.StatusCode}");
            }

            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            // Nothing that was refused is stored.
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.package"));

            (byte[] zip_Valid, byte[] bytes_Manifest_Valid, PackageSignature packageSignature_Valid) = OperatorPackage(eCDsa_Release, "operator.fact.valid", "1.0.0");
            string sha256 = System.Convert.ToHexStringLower(SHA256.HashData(zip_Valid));

            using (HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature_Valid, zip_Valid)))
            {
                NodePackagePublishResult nodePackagePublishResult = await ReadAsync<NodePackagePublishResult>(httpResponseMessage);
                Assert.Equal(sha256, nodePackagePublishResult.Sha256);
                Assert.NotEqual(Guid.Empty, nodePackagePublishResult.Id);

                string where = $"WHERE id = '{nodePackagePublishResult.Id}'";
                Assert.Equal(sha256, await ScalarAsync(npgsqlConnection, $"SELECT sha256 FROM node.package {where}"));
                Assert.Equal(System.Convert.ToHexStringLower(bytes_Manifest_Valid), await ScalarAsync(npgsqlConnection, $"SELECT encode(manifest_bytes, 'hex') FROM node.package {where}"));
                Assert.Equal(zip_Valid.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), await ScalarAsync(npgsqlConnection, $"SELECT octet_length(content) FROM node.package {where}"));
                Assert.Equal("1,64,1", await ScalarAsync(npgsqlConnection, $"SELECT trust || ',' || octet_length(signature) || ',' || created_by FROM node.package {where}"));
                Assert.Equal("operator.fact.valid,1.0.0", await ScalarAsync(npgsqlConnection, $"SELECT name || ',' || version FROM node.package {where}"));

                // The same ZIP again is the package it already is.
                using HttpResponseMessage httpResponseMessage_Repeat = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature_Valid, zip_Valid));
                NodePackagePublishResult nodePackagePublishResult_Repeat = await ReadAsync<NodePackagePublishResult>(httpResponseMessage_Repeat);
                Assert.Equal(nodePackagePublishResult.Id, nodePackagePublishResult_Repeat.Id);
                Assert.Equal(sha256, nodePackagePublishResult_Repeat.Sha256);
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.package"));
            }

            // The same name and version with other content is refused; another version is a new package.
            (byte[] zip_Conflict, byte[] _, PackageSignature packageSignature_Conflict) = OperatorPackage(eCDsa_Release, "operator.fact.valid", "1.0.0", fileBytes: [9, 9, 9]);
            using (HttpResponseMessage httpResponseMessage_Conflict = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature_Conflict, zip_Conflict)))
            {
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.Conflict, await NodeErrorCodeAsync(httpResponseMessage_Conflict, HttpStatusCode.Conflict));
            }

            (byte[] zip_Next, byte[] _, PackageSignature packageSignature_Next) = OperatorPackage(eCDsa_Release, "operator.fact.valid", "1.1.0", fileBytes: [9, 9, 9]);
            using (HttpResponseMessage httpResponseMessage_Next = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature_Next, zip_Next)))
            {
                await ReadAsync<NodePackagePublishResult>(httpResponseMessage_Next);
            }

            Assert.Equal("2", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.package"));
        }

        /// <summary>
        /// Proves the size limit of the publishing route (06 §7, 04 §8: 50 MiB for a system package): a package of exactly 50 MiB passes the size check and fails on what is inside it, so with 400, and one byte more answers 413 before the ZIP is read.
        /// <para>No database is needed: both are refused before the package is stored.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminPackagesController_Publish_SizeLimit()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            PackageSignature packageSignature = new(NodeSignatureAlgorithm.EcdsaP256Sha256, "release", System.Convert.ToBase64String(new byte[64]));

            using (HttpResponseMessage httpResponseMessage_Limit = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature, new byte[DiGi.Node.Constants.Limit.SystemPackageBytes])))
            {
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidRequest, await NodeErrorCodeAsync(httpResponseMessage_Limit, HttpStatusCode.BadRequest));
            }

            using (HttpResponseMessage httpResponseMessage_Over = await SendOperatorAsync(nodeWebAPIHost, "node/admin/packages", key, PublishBody(packageSignature, new byte[DiGi.Node.Constants.Limit.SystemPackageBytes + 1])))
            {
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.PayloadTooLarge, await NodeErrorCodeAsync(httpResponseMessage_Over, HttpStatusCode.RequestEntityTooLarge));
            }
        }

        /// <summary>
        /// Proves the withdrawal of a package at its route (05, the table <c>node.package</c>): its running job runs on and completes, its waiting job is not handed out and is cancelled with the reason <c>PackageDisabled</c> by the next pass of the sweep, a repeat answers 200, an unknown package answers 404, and a request that is refused leaves the package as it was.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminPackagesController_Disable_RunningJobsFinish()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "operator.fact.disabled");
            Guid jobId_Running = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            Assert.Equal(jobId_Running, nodeJobClaimResult.JobId);
            using (HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Running}/start", sessionToken, new NodeJobRequest(nodeJobClaimResult.ClaimId)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            Guid jobId_Waiting = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            string route = $"node/admin/packages/{packageId}/disable";
            string command_Disabled = $"SELECT count(*) FROM node.package WHERE id = '{packageId}' AND disabled_at IS NOT NULL";

            using (HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, route, key + "x", "{\"Reason\":\"Another key.\"}"))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
            }

            Assert.Equal("0", await ScalarAsync(npgsqlConnection, command_Disabled));

            using (HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, route, key, "The package is faulty."))
            {
                Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage));
            }

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, command_Disabled));
            Assert.Equal("3,0", await OperatorJobAsync(npgsqlConnection, jobId_Running));
            Assert.Equal("1,0", await OperatorJobAsync(npgsqlConnection, jobId_Waiting));

            using (HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Running}/complete", sessionToken, new NodeJobCompleteRequest(nodeJobClaimResult.ClaimId, "{\"done\": 1}", null, null)))
            {
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            using (HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, "node/jobs/claim", sessionToken, null))
            {
                Assert.Equal(HttpStatusCode.NoContent, httpResponseMessage.StatusCode);
            }

            _ = await nodeWebAPIHost.Converter.SweepNodeJobsAsync(null, null);
            Assert.Equal($"{(int)NodeJobStatus.Canceled},{(int)NodeJobReason.PackageDisabled}", await OperatorJobAsync(npgsqlConnection, jobId_Waiting));

            using (HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, route, key, "Withdrawn again."))
            {
                Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage));
            }

            using (HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/packages/{Guid.NewGuid()}/disable", key, "No such package."))
            {
                Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
            }
        }

        private static readonly byte[] operatorFileBytes = System.Text.Encoding.UTF8.GetBytes("assembly");

        /// <summary>
        /// Writes the body of the publishing route.
        /// </summary>
        /// <param name="packageSignature">The signature over the manifest.</param>
        /// <param name="zip">The package.</param>
        /// <returns>The JSON text.</returns>
        private static string PublishBody(PackageSignature packageSignature, byte[] zip)
        {
            return Core.Convert.ToSystem_String(new NodePackagePublishRequest(packageSignature, System.Convert.ToBase64String(zip)))!;
        }

        /// <summary>
        /// Builds the ZIP of a system package and the signature of its manifest.
        /// </summary>
        /// <param name="eCDsa">The key that signs the manifest.</param>
        /// <param name="name">The name of the package.</param>
        /// <param name="version">The version of the package.</param>
        /// <param name="fileBytes">The bytes of its one file, the ones the manifest lists unless <paramref name="fileBytes_Zipped"/> is given.</param>
        /// <param name="fileBytes_Zipped">The bytes the ZIP holds in place of the file, or null for the same.</param>
        /// <param name="path">The path of the file.</param>
        /// <param name="packageTrust">The trust level the manifest states.</param>
        /// <param name="wallClockMinutes">The wall-clock limit of the manifest.</param>
        /// <returns>The ZIP, the bytes of its manifest and the signature of them.</returns>
        private static (byte[] Zip, byte[] ManifestBytes, PackageSignature PackageSignature) OperatorPackage(ECDsa eCDsa, string name, string version, byte[]? fileBytes = null, byte[]? fileBytes_Zipped = null, string path = "lib/a.dll", PackageTrust packageTrust = PackageTrust.System, int wallClockMinutes = 720)
        {
            fileBytes ??= operatorFileBytes;

            PackageManifest packageManifest = new(
                name,
                version,
                packageTrust,
                PackageKind.Step,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("a.dll", "A.Step"),
                ["gis.read"],
                NodeSandboxMode.Lpac,
                "{}",
                [new PackageFile(path, System.Convert.ToHexStringLower(SHA256.HashData(fileBytes)), fileBytes.Length)],
                new PackageExecution(true, true, 5, false),
                new PackageRequirements(new MachineRequirement(2, 4096, 2, null, null, null, null, null), null),
                new PackageResources(2, 0, 1),
                new PackageLimits(wallClockMinutes, 4096, null, 16));

            byte[] bytes_Manifest = DiGi.Node.Convert.ToSystem_Bytes(packageManifest)!;
            PackageSignature packageSignature = new(NodeSignatureAlgorithm.EcdsaP256Sha256, "release", System.Convert.ToBase64String(eCDsa.SignData(bytes_Manifest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
            return (OperatorZip(bytes_Manifest, path, fileBytes_Zipped ?? fileBytes), bytes_Manifest, packageSignature);
        }

        /// <summary>
        /// Builds a package that the route must refuse, with the part of the message that tells why.
        /// </summary>
        /// <param name="eCDsa">The key that signs the manifest.</param>
        /// <param name="name">The name of the package.</param>
        /// <param name="message">The part of the message the refusal holds.</param>
        /// <param name="fileBytes">The bytes the ZIP holds in place of the file the manifest lists, or null for the same.</param>
        /// <param name="path">The path of the file.</param>
        /// <param name="packageTrust">The trust level the manifest states.</param>
        /// <param name="wallClockMinutes">The wall-clock limit of the manifest.</param>
        /// <returns>The name for the failure text, the ZIP, the signature and the part of the message.</returns>
        private static (string Name, byte[] Zip, PackageSignature PackageSignature, string Message) OperatorRefusal(ECDsa eCDsa, string name, string message, byte[]? fileBytes = null, string path = "lib/a.dll", PackageTrust packageTrust = PackageTrust.System, int wallClockMinutes = 720)
        {
            (byte[] zip, byte[] _, PackageSignature packageSignature) = OperatorPackage(eCDsa, name, "1.0.0", null, fileBytes, path, packageTrust, wallClockMinutes);
            return (name, zip, packageSignature, message);
        }

        /// <summary>
        /// Writes a ZIP with a manifest and one file.
        /// </summary>
        /// <param name="bytes_Manifest">The bytes of <c>manifest.json</c>.</param>
        /// <param name="path">The path of the file.</param>
        /// <param name="fileBytes">The bytes of the file.</param>
        /// <returns>The ZIP.</returns>
        private static byte[] OperatorZip(byte[] bytes_Manifest, string path, byte[] fileBytes)
        {
            using MemoryStream memoryStream = new();
            using (ZipArchive zipArchive = new(memoryStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string name, byte[] bytes) in new (string, byte[])[] { ("manifest.json", bytes_Manifest), (path, fileBytes) })
                {
                    using Stream stream = zipArchive.CreateEntry(name).Open();
                    stream.Write(bytes);
                }
            }

            return memoryStream.ToArray();
        }
    }
}
