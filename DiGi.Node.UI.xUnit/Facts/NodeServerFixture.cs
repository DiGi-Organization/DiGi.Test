using DiGi.Node.Classes;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.WebAPI.xUnit;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        private const string NodeDatabaseSkipReason = "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.";

        /// <summary>
        /// The in-process node server of the WebAPI facts with one account, one machine folder and the keys of the machine in memory. It removes the rows of its account when disposed.
        /// </summary>
        private sealed class NodeServerFixture : IAsyncDisposable
        {
            private readonly List<HttpClient> httpClients = [];

            private readonly List<Guid> jobIds = [];

            private readonly List<Guid> packageIds = [];

            private NpgsqlConnection? npgsqlConnection;

            private NodeServerFixture(NodeWebAPIHost nodeWebAPIHost, NodeTestClock nodeTestClock)
            {
                Host = nodeWebAPIHost;
                Clock = nodeTestClock;
                User = nodeWebAPIHost.UserDirectory.CreateUser();
            }

            public NodeTestClock Clock { get; }

            public string DirectoryPath { get; } = NewNodeDirectory();

            public NodeWebAPIHost Host { get; }

            public string IdentityPath => Path.Combine(DirectoryPath, "identity.json");

            public MemoryNodeKeyStore KeyStore { get; } = new();

            public string MachineName { get; } = "ui-fact-" + Guid.NewGuid().ToString("N");

            /// <summary>The keys the store removed while the server still held them as the current key of a machine.</summary>
            public List<string> PrematureDeletes { get; } = [];

            public NodeUser User { get; }

            public static async Task<NodeServerFixture> CreateAsync(NodeTestClock? nodeTestClock = null, DiGi.Node.WebAPI.Classes.NodeAdminConfiguration? nodeAdminConfiguration = null, Action<IServiceCollection>? action_Services = null)
            {
                NodeTestClock nodeTestClock_Used = nodeTestClock ?? new();
                NodeServerFixture result = new(await NodeWebAPIHost.CreateAsync(nodeAdminConfiguration, timeProvider: nodeTestClock_Used, action_Services: action_Services), nodeTestClock_Used);
                if (!result.Host.HasDatabase)
                {
                    return result;
                }

                string path = Path.Combine(Core.xUnit.Query.UserFilesDirectory(typeof(NodeWebAPIHost).Assembly)!, "Node_WebAPI_PostgreSQL_Test.conf");
                NpgsqlConnection? npgsqlConnection_New = DiGi.PostgreSQL.Create.NpgsqlConnection(DiGi.PostgreSQL.Create.ConnectionData(DiGi.PostgreSQL.Create.PostgreSQLConfigurationFile(path)));
                Assert.NotNull(npgsqlConnection_New);
                await npgsqlConnection_New.OpenAsync();
                result.npgsqlConnection = npgsqlConnection_New;

                Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection_New));

                // A stop a fact of the server left behind would refuse every pairing.
                await result.ExecuteAsync("DELETE FROM node.service_stop");

                result.KeyStore.Deleting = (name, publicKey) =>
                {
                    using NpgsqlCommand npgsqlCommand = new("SELECT count(*) FROM node.node WHERE user_id = @user_id AND public_key = @public_key AND revoked_at IS NULL", npgsqlConnection_New);
                    npgsqlCommand.Parameters.AddWithValue("user_id", result.User.UserId);
                    npgsqlCommand.Parameters.AddWithValue("public_key", publicKey);

                    // A new pairing may drop the key of the machine it replaced; a rotation may not drop the accepted one.
                    Guid? nodeId = DiGi.Node.UI.Create.NodeIdentity(result.IdentityPath)?.NodeId;
                    using NpgsqlCommand npgsqlCommand_Identity = new("SELECT public_key FROM node.node WHERE id = @id", npgsqlConnection_New);
                    npgsqlCommand_Identity.Parameters.AddWithValue("id", nodeId ?? Guid.Empty);

                    if (System.Convert.ToInt64(npgsqlCommand.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0 && string.Equals(npgsqlCommand_Identity.ExecuteScalar() as string, publicKey, StringComparison.Ordinal))
                    {
                        result.PrematureDeletes.Add(name);
                    }
                };

                return result;
            }

            public async Task ApproveAsync(string? userCode)
            {
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/user/pairings/approve")
                {
                    Content = new StringContent(Core.Convert.ToSystem_String(new NodePairingApproveRequest(userCode, null, null))!, Encoding.UTF8, "application/json")
                };
                httpRequestMessage.Headers.Authorization = new("Bearer", UserToken());
                using HttpResponseMessage httpResponseMessage = await Host.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            public (NodeWebAPIClient Client, NodeFaultHandler Handler) Client()
            {
                NodeFaultHandler nodeFaultHandler = new(((TestServer)Host.Services.GetRequiredService<IServer>()).CreateHandler());
                HttpClient httpClient = new(nodeFaultHandler) { BaseAddress = new Uri("http://localhost/") };
                httpClients.Add(httpClient);

                return (new NodeWebAPIClient(httpClient, "0.1.0"), nodeFaultHandler);
            }

            public async ValueTask DisposeAsync()
            {
                if (npgsqlConnection is not null)
                {
                    await ExecuteAsync($"DELETE FROM node.event WHERE recipient_user_id = {User.UserId}");
                    await ExecuteAsync($"DELETE FROM node.pairing WHERE machine_name = '{MachineName}'");
                    await ExecuteAsync($"DELETE FROM node.artifact_upload WHERE user_id = {User.UserId}");
                    List<string> sha256s = [];
                    await using (NpgsqlCommand npgsqlCommand = new($"DELETE FROM node.artifact_ref WHERE owner_user_id = {User.UserId} RETURNING sha256", npgsqlConnection))
                    await using (NpgsqlDataReader npgsqlDataReader = await npgsqlCommand.ExecuteReaderAsync())
                    {
                        while (await npgsqlDataReader.ReadAsync())
                        {
                            sha256s.Add(npgsqlDataReader.GetString(0));
                        }
                    }

                    // An artifact is addressed by its content, so another account may hold the same one (the weather of a
                    // workflow): then both its row and its file stay.
                    foreach (string sha256 in sha256s)
                    {
                        if (await ScalarAsync($"DELETE FROM node.artifact WHERE sha256 = '{sha256}' AND NOT EXISTS (SELECT 1 FROM node.artifact_ref WHERE sha256 = '{sha256}') RETURNING sha256") is not null)
                        {
                            File.Delete(ArtifactPath(sha256));
                        }
                    }

                    foreach (Guid jobId in jobIds)
                    {
                        await ExecuteAsync($"DELETE FROM node.job WHERE id = '{jobId}'");
                    }

                    // The jobs a workflow made, which no list here holds, and the workflow itself.
                    await ExecuteAsync($"DELETE FROM node.job WHERE user_id = {User.UserId}; DELETE FROM node.workflow_step WHERE workflow_id IN (SELECT id FROM node.workflow WHERE owner_user_id = {User.UserId}); DELETE FROM node.workflow WHERE owner_user_id = {User.UserId}");

                    foreach (Guid packageId in packageIds)
                    {
                        await ExecuteAsync($"DELETE FROM node.package WHERE id = '{packageId}'");
                    }

                    await ExecuteAsync($"DELETE FROM node.node WHERE user_id = {User.UserId}");
                    await npgsqlConnection.DisposeAsync();
                }

                foreach (HttpClient httpClient in httpClients)
                {
                    httpClient.Dispose();
                }

                await Host.DisposeAsync();
                Directory.Delete(DirectoryPath, true);
            }

            /// <summary>Makes a machine paired long enough ago to take the jobs meant for any machine of its account: a new one takes only those aimed at it.</summary>
            public async Task AgeMachineAsync(Guid nodeId)
            {
                await ExecuteAsync($"UPDATE node.node SET created_at = created_at - interval '2 days' WHERE id = '{nodeId}'; UPDATE node.node_access SET accepted_at = accepted_at - interval '2 days' WHERE node_id = '{nodeId}'");
            }

            /// <summary>Publishes a signed package as the pipeline does, in place of one of the same name. It is removed with the fixture.</summary>
            public async Task PublishPackageAsync(PackageManifest packageManifest, byte[] bytes_Manifest, byte[] signature, byte[] package)
            {
                Guid packageId = Guid.NewGuid();
                packageIds.Add(packageId);
                await ExecuteAsync($"DELETE FROM node.package WHERE name = '{packageManifest.Name}'");
                Assert.Equal(DiGi.Node.PostgreSQL.Enums.NodeInsertOutcome.Inserted, await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(npgsqlConnection, packageId, packageManifest, PackageHash(package), signature, DiGi.Node.Enums.NodeSignatureAlgorithm.EcdsaP256Sha256, package, null, null, DiGi.Node.Enums.NodePackageCreator.Pipeline, null, bytes_Manifest));
            }

            /// <summary>Starts a workflow on the own machines, as the run form of the web does.</summary>
            public async Task<Guid> StartWorkflowAsync(string name, string version, string parametersJson)
            {
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/user/workflows")
                {
                    Content = new StringContent(Core.Convert.ToSystem_String(new NodeWorkflowCreateRequest(name, version, parametersJson, DiGi.Node.Enums.NodeJobTarget.OwnNodes, null, Guid.NewGuid()))!, Encoding.UTF8, "application/json")
                };
                httpRequestMessage.Headers.Authorization = new("Bearer", UserToken());
                using HttpResponseMessage httpResponseMessage = await Host.HttpClient.SendAsync(httpRequestMessage);
                string content = await httpResponseMessage.Content.ReadAsStringAsync();
                Assert.True(httpResponseMessage.IsSuccessStatusCode, $"{(int)httpResponseMessage.StatusCode}: {content}");
                return Core.Convert.ToDiGi<NodeWorkflowStateResult>(content)![0]!.Id;
            }

            /// <summary>Cancels a job as its owner does on the web.</summary>
            /// <summary>Puts objects on the server, as a step of a type no user may upload would leave them.</summary>
            public async Task<string> InsertObjectsAsync(byte[] content, string typeName, int count)
            {
                string sha256 = DiGi.Node.Query.NodeArtifactContentResult(new MemoryStream(content), DiGi.Node.Enums.NodeArtifactKind.Object, [typeName], []).Sha256!;
                byte[] stored = ArtifactGzip(content);
                Directory.CreateDirectory(Path.GetDirectoryName(ArtifactPath(sha256))!);
                await File.WriteAllBytesAsync(ArtifactPath(sha256), stored);
                await ExecuteAsync($"INSERT INTO node.artifact (sha256, kind, type_names, element_count, stored_sha256, stored_bytes, content_bytes) VALUES ('{sha256}', {(int)DiGi.Node.Enums.NodeArtifactKind.Object}, ARRAY['{typeName}'], {count}, '{PackageHash(stored)}', {stored.Length}, {content.Length}); INSERT INTO node.artifact_ref (owner_user_id, sha256, role) VALUES ({User.UserId}, '{sha256}', {(int)DiGi.Node.Enums.NodeArtifactRole.Output})");
                return sha256;
            }

            /// <summary>Uploads a CSV file as the user does on the web.</summary>
            public async Task<string> UploadFileAsync(byte[] content, string fileName)
            {
                string sha256 = DiGi.Node.Query.NodeArtifactContentResult(new MemoryStream(content), DiGi.Node.Enums.NodeArtifactKind.File, null, null).Sha256!;
                string json = Core.Convert.ToSystem_String(new NodeArtifactUploadRequest(DiGi.Node.Enums.NodeArtifactKind.File, sha256, "text/csv", fileName, null))!;
                using HttpResponseMessage httpResponseMessage = await SendArtifactAsync(HttpMethod.Post, "uploads", new StringContent(json, Encoding.UTF8, "application/json"));
                Guid uploadId = Core.Convert.ToDiGi<NodeArtifactUploadResult>(await httpResponseMessage.Content.ReadAsStringAsync())![0]!.UploadId;
                (await SendArtifactAsync(HttpMethod.Put, $"uploads/{uploadId}/parts/1", new ByteArrayContent(ArtifactGzip(content)))).Dispose();
                (await SendArtifactAsync(HttpMethod.Post, $"uploads/{uploadId}/commit")).Dispose();
                return sha256;
            }

            /// <summary>Downloads an artifact as the user does on the web.</summary>
            public async Task<(byte[] Content, byte[] Stored, string ETag)> DownloadAsync(string sha256)
            {
                using HttpResponseMessage httpResponseMessage = await SendArtifactAsync(HttpMethod.Get, sha256);
                byte[] stored = await httpResponseMessage.Content.ReadAsByteArrayAsync();
                using System.IO.Compression.GZipStream gZipStream = new(new MemoryStream(stored), System.IO.Compression.CompressionMode.Decompress);
                using MemoryStream memoryStream = new();
                await gZipStream.CopyToAsync(memoryStream);
                return (memoryStream.ToArray(), stored, httpResponseMessage.Headers.ETag!.Tag);
            }

            /// <summary>Lets the time of a claim run out, through both rules of the server: the lease, then the wait for the machine.</summary>
            public async Task ExpireJobAsync(Guid jobId)
            {
                foreach (string column in new[] { "claimed_at", "interrupted_at" })
                {
                    await ExecuteAsync($"UPDATE node.job SET {column} = now() - interval '60 days' WHERE id = '{jobId}'");
                    Assert.NotNull(await DiGi.Node.PostgreSQL.Modify.SweepNodeJobsAsync(npgsqlConnection, [User.UserId], null));
                }
            }

            private static byte[] ArtifactGzip(byte[] content)
            {
                using MemoryStream memoryStream = new();
                using (System.IO.Compression.GZipStream gZipStream = new(memoryStream, System.IO.Compression.CompressionLevel.Fastest, true))
                {
                    gZipStream.Write(content);
                }

                return memoryStream.ToArray();
            }

            private static string ArtifactPath(string sha256)
            {
                return Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, "artifacts", sha256[..2], sha256 + ".gz");
            }

            private async Task<HttpResponseMessage> SendArtifactAsync(HttpMethod httpMethod, string route, HttpContent? httpContent = null)
            {
                using HttpRequestMessage httpRequestMessage = new(httpMethod, "node/user/artifacts/" + route) { Content = httpContent };
                httpRequestMessage.Headers.Authorization = new("Bearer", UserToken());
                HttpResponseMessage result = await Host.HttpClient.SendAsync(httpRequestMessage);
                Assert.True(result.IsSuccessStatusCode, $"{(int)result.StatusCode} {route}: {(result.IsSuccessStatusCode ? null : await result.Content.ReadAsStringAsync())}");
                return result;
            }

            public async Task CancelJobAsync(Guid jobId)
            {
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, $"node/user/jobs/{jobId}/cancel") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                httpRequestMessage.Headers.Authorization = new("Bearer", UserToken());
                using HttpResponseMessage httpResponseMessage = await Host.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            /// <summary>Queues a job of a new package for one machine of the account.</summary>
            public async Task<Guid> OfferJobAsync(Guid nodeId, byte[]? manifest = null, byte[]? signature = null, byte[]? package = null, string inputJson = "{}", IEnumerable<string>? sha256s = null)
            {
                Guid packageId = Guid.NewGuid();
                byte[] content = package ?? packageId.ToByteArray();
                DiGi.Node.Classes.PackageManifest packageManifest = manifest is not null ? Core.Convert.ToDiGi<DiGi.Node.Classes.PackageManifest>(Encoding.UTF8.GetString(manifest))![0]! : new("UIJobsFact" + packageId.ToString("N"), "1.0.0", DiGi.Node.Enums.PackageTrust.System, DiGi.Node.Enums.PackageKind.Task, 1, null, null, null, null, DiGi.Node.Enums.NodeSandboxMode.Undefined, null, null, new DiGi.Node.Classes.PackageExecution(true, false, 5, false), null, null, new DiGi.Node.Classes.PackageLimits(null, 256, null, null));
                packageIds.Add(packageId);
                Assert.Equal(DiGi.Node.PostgreSQL.Enums.NodeInsertOutcome.Inserted, await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(npgsqlConnection, packageId, packageManifest, System.Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)), signature ?? [1], DiGi.Node.Enums.NodeSignatureAlgorithm.EcdsaP256Sha256, content, null, null, DiGi.Node.Enums.NodePackageCreator.Pipeline, null, manifest ?? Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String(packageManifest)!)));

                DiGi.Node.Classes.NodeJob nodeJob = new(Guid.NewGuid(), User.UserId, User.Email, packageId, null, DiGi.Node.Enums.NodeJobTarget.Node, nodeId, null, null, null, inputJson, null, DiGi.Node.Enums.NodeJobStatus.Queued, DiGi.Node.Enums.NodeJobReason.Undefined, null, null, null, 0, null, 0, null, null, null, null, null, null, null, null, false);
                jobIds.Add(nodeJob.Id);
                DiGi.Node.PostgreSQL.Classes.NodeJobInsertResult nodeJobInsertResult = await DiGi.Node.PostgreSQL.Modify.InsertNodeJobAsync(npgsqlConnection, nodeJob, DiGi.Node.Enums.NodeJobCreator.User, null, null);
                Assert.Equal(DiGi.Node.PostgreSQL.Enums.NodeInsertOutcome.Inserted, nodeJobInsertResult.Outcome);
                if (sha256s is not null)
                {
                    await ExecuteAsync($"UPDATE node.job SET input_artifacts = ARRAY['{string.Join("','", sha256s)}'] WHERE id = '{nodeJob.Id}'");
                }

                return nodeJob.Id;
            }

            /// <summary>What the server holds of a job: status, reason, claims made and progress.</summary>
            public async Task<(DiGi.Node.Enums.NodeJobStatus Status, int Attempts)> JobAsync(Guid jobId)
            {
                return ((DiGi.Node.Enums.NodeJobStatus)System.Convert.ToInt32(await ScalarAsync($"SELECT status FROM node.job WHERE id = '{jobId}'"), System.Globalization.CultureInfo.InvariantCulture),
                    System.Convert.ToInt32(await ScalarAsync($"SELECT attempts FROM node.job WHERE id = '{jobId}'"), System.Globalization.CultureInfo.InvariantCulture));
            }

            /// <summary>Makes the key of the machine old enough to be rotated.</summary>
            public void MakeRotationDue()
            {
                NodeIdentity nodeIdentity = ReadNodeIdentity(IdentityPath);
                Assert.True(new NodeIdentity(nodeIdentity.NodeId, nodeIdentity.KeyName, nodeIdentity.KeyKind, nodeIdentity.PendingKeyName, Clock.UtcNow - Timing.KeyRotationDue).Write(IdentityPath));
            }

            public async Task<NodePairingFlowResult> PairAsync(DiGi.Node.UI.Interfaces.INodeMachine? nodeMachine = null)
            {
                (NodeWebAPIClient nodeWebAPIClient, _) = Client();

                NodePairingResult? nodePairingResult = null;
                bool approved = false;
                NodePairingFlow nodePairingFlow = new(KeyStore, nodeWebAPIClient, IdentityPath, Clock, async (delay, cancellationToken) =>
                {
                    if (!approved)
                    {
                        approved = true;
                        await ApproveAsync(nodePairingResult!.UserCode);
                    }

                    Clock.UtcNow += delay;
                }, nodeMachine);

                NodePairingFlowResult result = await nodePairingFlow.PairAsync(MachineName, x => nodePairingResult = x);
                Assert.Equal(DiGi.Node.UI.Enums.NodePairingStatus.Paired, result.Status);

                return result;
            }

            public async Task RemoveMachineAsync(Guid nodeId)
            {
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Delete, $"node/user/nodes?id={nodeId}");
                httpRequestMessage.Headers.Authorization = new("Bearer", UserToken());
                using HttpResponseMessage httpResponseMessage = await Host.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            }

            /// <summary>Writes an event about the machine to its owner, as the server does.</summary>
            public async Task WriteOwnerEventAsync(Guid nodeId, DiGi.Node.Enums.NodeEventType nodeEventType, DiGi.Node.Enums.NodeEventSeverity nodeEventSeverity)
            {
                Assert.Equal(1, await DiGi.Node.PostgreSQL.Modify.InsertNodeOwnerEventAsync(npgsqlConnection, nodeId, nodeEventType, nodeEventSeverity, DiGi.Node.Enums.NodeEventActor.System));
            }

            public async Task<object?> ScalarAsync(string commandText)
            {
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                object? result = await npgsqlCommand.ExecuteScalarAsync();
                return result is DBNull ? null : result;
            }

            /// <summary>The current and the pending public key the server holds for the machine.</summary>
            public async Task<(string? PublicKey, string? PendingPublicKey)> ServerKeysAsync(Guid? nodeId)
            {
                return (await ScalarAsync($"SELECT public_key FROM node.node WHERE id = '{nodeId}'") as string,
                    await ScalarAsync($"SELECT pending_public_key FROM node.node WHERE id = '{nodeId}'") as string);
            }

            private async Task ExecuteAsync(string commandText)
            {
                await using NpgsqlCommand npgsqlCommand = new(commandText, npgsqlConnection);
                await npgsqlCommand.ExecuteNonQueryAsync();
            }

            // A user session as the user extension mints it, signed in just now.
            private string UserToken()
            {
                DiGi.WebAPI.Classes.SecurityKey securityKey = Host.SecurityKeyManager.SecurityKeys.First();

                System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler jwtSecurityTokenHandler = new();
                Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor securityTokenDescriptor = new()
                {
                    Subject = new System.Security.Claims.ClaimsIdentity(
                    [
                        new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Email, User.Email!),
                        new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
                        new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.AuthTime, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), System.Security.Claims.ClaimValueTypes.Integer64)
                    ]),
                    Expires = DateTime.UtcNow.AddHours(1),
                    SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(securityKey.GetBytes()), Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256Signature),
                };

                return jwtSecurityTokenHandler.WriteToken(jwtSecurityTokenHandler.CreateToken(securityTokenDescriptor));
            }
        }
    }
}