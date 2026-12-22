using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves the heartbeat contract of 04 §3: a full report of the tray is stored as it stands - the application version, the display name and the processor use are read back from the machine row - and the answer carries the documented defaults: a 120-second lease, a 600-second resume window, an 86400-second resume limit, a 15-second next heartbeat and a 10-second long-poll ceiling, the display name, no job, no <c>Code</c> and no cancellations.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_BasicHeartbeat()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            NodeHeldJob nodeHeldJob = new(Guid.NewGuid(), Guid.NewGuid());
            NodeBudget nodeBudget = new(4, 4096, 10, 0);
            NodeHeartbeatSettings nodeHeartbeatSettings = new(null, null, false, false, false, true);
            NodeHeartbeatRequest nodeHeartbeatRequest = new(
                "0.1.0",
                null,
                null,
                null,
                null,
                "Studio",
                NodeState.Idle,
                NodeBusyReason.Undefined,
                true,
                [nodeHeldJob],
                nodeBudget,
                2048,
                42,
                null,
                null,
                false,
                1000,
                25,
                nodeHeartbeatSettings);

            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=0") { Content = Json(nodeHeartbeatRequest) };
            httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            NodeHeartbeatResult? nodeHeartbeatResult = Core.Convert.ToDiGi<NodeHeartbeatResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeHeartbeatResult);

            // The answer the tray plans its next steps with.
            Assert.Equal(120, nodeHeartbeatResult!.LeaseSeconds);
            Assert.Equal(600, nodeHeartbeatResult.ResumeWindowSeconds);
            Assert.Equal(86400, nodeHeartbeatResult.ResumeLimitSeconds);
            Assert.Equal(15, nodeHeartbeatResult.NextHeartbeatSeconds);
            Assert.Equal(10, nodeHeartbeatResult.MaxWaitSeconds);
            Assert.Equal("Studio", nodeHeartbeatResult.DisplayName);
            Assert.False(nodeHeartbeatResult.JobAvailable);
            Assert.Null(nodeHeartbeatResult.Code);
            Assert.Empty(nodeHeartbeatResult.NodeJobCancellations ?? []);

            // The one UPDATE of 04 §3 stored what the machine reported.
            DiGi.Node.Classes.Node? node = await nodeWebAPIHost.Converter.NodeAsync(nodeId);
            Assert.NotNull(node);
            Assert.Equal("0.1.0", node!.AppVersion);
            Assert.Equal("Studio", node.DisplayName);
            Assert.Equal(42, node.CpuPercent);
        }

        /// <summary>
        /// Proves the long poll of 04 §3.3 (D39): a heartbeat with <c>?wait=10</c> is held until a job it could claim is inserted and the signal wakes it, and then answers within a second of the wake with <c>jobAvailable</c> true.
        /// <para>The wake stands in for the job-creating route of stage 6, which will call the same <c>NodeHeartbeatSignal</c> through the insert path.</para>
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_HeldHeartbeatWakes()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            // The machine is ready to claim: its report carries the specification, the budget and the runtime API
            // the claim filters on.
            NodeSpecification nodeSpecification = new(null, null, null, null, null, 26100, null, null, null, null);
            NodeBudget nodeBudget = new(4, 4096, 10, 0);
            NodeHeartbeatRequest nodeHeartbeatRequest = new(
                "0.1.0",
                null,
                null,
                1,
                null,
                "Studio",
                NodeState.Idle,
                NodeBusyReason.Undefined,
                true,
                null,
                nodeBudget,
                2048,
                42,
                null,
                nodeSpecification,
                false,
                1000,
                25,
                null);

            using CancellationTokenSource cancellationTokenSource = new();
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=10") { Content = Json(nodeHeartbeatRequest) };
            httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
            Task<HttpResponseMessage> httpResponseMessage_Task = nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage, cancellationTokenSource.Token);

            // The heartbeat is held: nothing was there to say when it arrived.
            Stopwatch stopwatch_Held = Stopwatch.StartNew();
            while (!nodeWebAPIHost.HeartbeatSignal.IsHeld(nodeId) && stopwatch_Held.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(10);
            }
            Assert.True(nodeWebAPIHost.HeartbeatSignal.IsHeld(nodeId), "The heartbeat was never held open.");

            // A job the machine could claim appears - a package and a job naming this machine - the way the
            // job route of stage 6 will insert them.
            Guid packageId = Guid.NewGuid();
            byte[] content = [1, 2, 3];
            PackageManifest packageManifest = new("HeartbeatWakeFact", "1.0.0", PackageTrust.System, PackageKind.Task, 1, null, null, null, null, NodeSandboxMode.Undefined, null, null, null, null, null, new PackageLimits(null, 256, null, null));
            NodeInsertOutcome nodeInsertOutcome_Package = await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(
                npgsqlConnection,
                packageId,
                packageManifest,
                System.Convert.ToHexStringLower(SHA256.HashData(content)),
                [1],
                NodeSignatureAlgorithm.EcdsaP256Sha256,
                content,
                null,
                null,
                NodePackageCreator.Pipeline,
                null);
            Assert.Equal(NodeInsertOutcome.Inserted, nodeInsertOutcome_Package);

            NodeJob nodeJob = new(
                Guid.NewGuid(),
                nodeUser.UserId,
                nodeUser.Email,
                packageId,
                null,
                NodeJobTarget.Node,
                nodeId,
                null,
                null,
                null,
                "{}",
                null,
                NodeJobStatus.Queued,
                NodeJobReason.Undefined,
                null,
                null,
                null,
                0,
                null,
                0,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                false);
            NodeJobInsertResult nodeJobInsertResult = await DiGi.Node.PostgreSQL.Modify.InsertNodeJobAsync(npgsqlConnection, nodeJob, NodeJobCreator.User, null, null);
            Assert.Equal(NodeInsertOutcome.Inserted, nodeJobInsertResult.Outcome);

            // The wake the insert path will call; the answer must arrive well under a second after it.
            Stopwatch stopwatch_Wake = Stopwatch.StartNew();
            nodeWebAPIHost.HeartbeatSignal.Wake(nodeId);
            using HttpResponseMessage httpResponseMessage = await httpResponseMessage_Task;
            stopwatch_Wake.Stop();
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            NodeHeartbeatResult? nodeHeartbeatResult = Core.Convert.ToDiGi<NodeHeartbeatResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeHeartbeatResult);
            Assert.True(nodeHeartbeatResult!.JobAvailable);
            Assert.Null(nodeHeartbeatResult.Code);
            Assert.True(stopwatch_Wake.Elapsed < TimeSpan.FromSeconds(1), $"The answer arrived {stopwatch_Wake.Elapsed} after the wake.");
        }

        /// <summary>
        /// Proves that <c>heartbeat.maxWaitSeconds = 0</c> restores plain polling (D39): a heartbeat that asks to be held 30 seconds answers in about two without ever being held, and the answer itself reports <c>maxWaitSeconds</c> 0.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_MaxWaitZeroPolls()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            NodeSettingChangeResult nodeSettingChangeResult = await nodeWebAPIHost.Converter.SetNodeSettingAsync("heartbeat.maxWaitSeconds", NodeSettingSource.Platform, null, 0, "The fact proves that maxWaitSeconds 0 restores plain polling.");
            Assert.Equal(NodeSettingChangeOutcome.Stored, nodeSettingChangeResult.Outcome);
            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=30") { Content = Json(NewHeartbeatRequest("0.1.0")) };
                httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                stopwatch.Stop();
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                NodeHeartbeatResult? nodeHeartbeatResult = Core.Convert.ToDiGi<NodeHeartbeatResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.NotNull(nodeHeartbeatResult);
                Assert.Equal(0, nodeHeartbeatResult!.MaxWaitSeconds);
                Assert.False(nodeHeartbeatResult.JobAvailable);
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"The answer arrived {stopwatch.Elapsed} after the request.");
                Assert.False(nodeWebAPIHost.HeartbeatSignal.IsHeld(nodeId));
            }
            finally
            {
                NodeSettingChangeResult nodeSettingChangeResult_Reset = await nodeWebAPIHost.Converter.ResetNodeSettingAsync("heartbeat.maxWaitSeconds", NodeSettingSource.Platform, null, "The fact leaves the setting as it found it.");
                Assert.Equal(NodeSettingChangeOutcome.Stored, nodeSettingChangeResult_Reset.Outcome);
            }
        }

        /// <summary>
        /// Proves the kill switch of D36 on the heartbeat: with <c>Node.json</c> switched off, the heartbeat still answers 200 - the machine keeps heartbeating while the service is off - but with <c>Code</c> <c>NodeServiceDisabled</c> and no job, while the approval of a pairing answers 503 beside it.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_KillSwitch()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            // A pairing that waits for its approval while the service is still on.
            using ECDsa eCDsa_Pairing = NewNodeKey();
            NodePairingRequest nodePairingRequest = new("Desktop", null, null, null, PublicKeyOf(eCDsa_Pairing), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Pairing = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
            using HttpResponseMessage httpResponseMessage_Pairing = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Pairing);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Pairing.StatusCode);
            NodePairingResult? nodePairingResult = Core.Convert.ToDiGi<NodePairingResult>(await httpResponseMessage_Pairing.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodePairingResult);
            string userCode = nodePairingResult!.UserCode!;

            string path = Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration);
            try
            {
                // The touch past now forces NodeServiceState to read the file again at once.
                await File.WriteAllTextAsync(path, "{ \"Enabled\": false }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

                // The heartbeat is answered as usual, but its Code says why nothing is claimed (D36).
                using HttpRequestMessage httpRequestMessage_Heartbeat = new(HttpMethod.Post, "node/heartbeat?wait=0") { Content = Json(NewHeartbeatRequest("0.1.0")) };
                httpRequestMessage_Heartbeat.Headers.Authorization = new("Bearer", sessionToken);
                using HttpResponseMessage httpResponseMessage_Heartbeat = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Heartbeat);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Heartbeat.StatusCode);
                NodeHeartbeatResult? nodeHeartbeatResult = Core.Convert.ToDiGi<NodeHeartbeatResult>(await httpResponseMessage_Heartbeat.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.NotNull(nodeHeartbeatResult);
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NodeServiceDisabled, nodeHeartbeatResult!.Code);
                Assert.False(nodeHeartbeatResult.JobAvailable);

                // The approval beside it is refused with 503.
                NodePairingApproveRequest nodePairingApproveRequest = new(userCode, null, null);
                using HttpRequestMessage httpRequestMessage_Approve = new(HttpMethod.Post, "node/user/pairings/approve") { Content = Json(nodePairingApproveRequest) };
                httpRequestMessage_Approve.Headers.Authorization = new("Bearer", token);
                using HttpResponseMessage httpResponseMessage_Approve = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Approve);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, httpResponseMessage_Approve.StatusCode);
                NodeErrorResult? nodeErrorResult = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Approve.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NodeServiceDisabled, nodeErrorResult!.Code);
            }
            finally
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
            }
        }

        /// <summary>
        /// Proves the version rules of D91 on the heartbeat: with <c>Node.json</c> carrying <c>minimumVersion 99.0.0</c> - the test host has no release information, so no minimum is ignored (D10) - a tray reporting 0.1.0 answers <c>jobAvailable</c> false and <c>Code</c> <c>UpdateRequired</c> while one reporting 99.0.0 answers no <c>Code</c>, and the announced <c>nextMinimumVersion</c> applies by itself on its date: in the past it makes the 0.1.0 tray update-required, in the future it does not.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_VersionRules()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            string path = Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration);
            try
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true, \"MinimumVersion\": \"99.0.0\" }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

                NodeHeartbeatResult? nodeHeartbeatResult_Old = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0");
                Assert.False(nodeHeartbeatResult_Old!.JobAvailable);
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.UpdateRequired, nodeHeartbeatResult_Old.Code);

                NodeHeartbeatResult? nodeHeartbeatResult_New = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "99.0.0");
                Assert.Null(nodeHeartbeatResult_New!.Code);

                // The announced minimum applies by itself once its date has passed.
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true, \"NextMinimumVersion\": \"99.0.0\", \"NextMinimumVersionAt\": \"2020-01-01T00:00:00+00:00\" }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
                NodeHeartbeatResult? nodeHeartbeatResult_Past = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0");
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.UpdateRequired, nodeHeartbeatResult_Past!.Code);

                // A date in the future changes nothing yet.
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true, \"NextMinimumVersion\": \"99.0.0\", \"NextMinimumVersionAt\": \"2120-01-01T00:00:00+00:00\" }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(3));
                NodeHeartbeatResult? nodeHeartbeatResult_Future = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0");
                Assert.Null(nodeHeartbeatResult_Future!.Code);
            }
            finally
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(4));
            }
        }

        /// <summary>
        /// Proves the guard of D91 against a minimum that would refuse every tray alive: with a <c>release.json</c> of version 1.0.0 beside it, a <c>Node.json</c> asking for <c>minimumVersion 99.0.0</c> leaves the service without a minimum rather than with the impossible one, the first valid minimum 1.0.0 is kept, and a later write of 99.0.0 leaves the last valid minimum 1.0.0 standing.
        /// <para>This one needs no database: it reads <see cref="DiGi.Node.WebAPI.Classes.NodeServiceState"/> over a temporary directory.</para>
        /// </summary>
        [Fact]
        public void NodeServiceState_MinimumAboveNewestReleaseIsIgnored()
        {
            string directory = TemporaryDirectory();
            string directory_Releases = Path.Combine(directory, "releases");
            Directory.CreateDirectory(directory_Releases);
            NodeRelease nodeRelease = new("1.0.0", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 1234, new string('a', 64), "Setup.exe");
            File.WriteAllText(Path.Combine(directory_Releases, DiGi.Node.WebAPI.Constants.FileName.NodeRelease), Core.Convert.ToSystem_String(nodeRelease));

            DiGi.Node.WebAPI.Classes.NodeServiceState nodeServiceState = new(directory);

            // A minimum above the newest release is ignored; without a valid one before, there is none.
            WriteNodeConfigurationMinimum(directory, "99.0.0", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.NotEqual("99.0.0", nodeServiceState.NodeConfiguration.MinimumVersion);
            Assert.Null(nodeServiceState.NodeConfiguration.MinimumVersion);

            // The first valid minimum is kept.
            WriteNodeConfigurationMinimum(directory, "1.0.0", new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc));
            Assert.Equal("1.0.0", nodeServiceState.NodeConfiguration.MinimumVersion);

            // And so is the last valid one when the impossible minimum is written again.
            WriteNodeConfigurationMinimum(directory, "99.0.0", new DateTime(2026, 1, 1, 2, 0, 0, DateTimeKind.Utc));
            Assert.Equal("1.0.0", nodeServiceState.NodeConfiguration.MinimumVersion);
        }

        /// <summary>
        /// Proves the session gates of the heartbeat (04 §2.1 rule 6, D2): a session the pending key of a rotation opened answers 401 <c>InvalidSignature</c> because a pending key may only confirm its rotation, and a session of a key 31 days old answers 401 because such a key may only rotate - while <c>node/key/rotate</c> accepts that very session beside it.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_SessionGates()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();

            // A rotation registers the new key as pending; the session that key opens is the pending one.
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            using ECDsa eCDsa_New = NewNodeKey();
            string challenge_Rotate = await ChallengeAsync(nodeWebAPIHost, nodeId);
            byte[]? bytes = DiGi.Node.Query.KeyRotationSignatureBytes(nodeId, challenge_Rotate, PublicKeyOf(eCDsa_New));
            NodeKeyRotateRequest nodeKeyRotateRequest = new(PublicKeyOf(eCDsa_New), NodeKeyKind.Software, challenge_Rotate, SignatureOf(eCDsa, bytes), SignatureOf(eCDsa_New, bytes));
            using HttpRequestMessage httpRequestMessage_Rotate = new(HttpMethod.Post, "node/key/rotate") { Content = Json(nodeKeyRotateRequest) };
            httpRequestMessage_Rotate.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage_Rotate = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Rotate);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Rotate.StatusCode);

            string sessionToken_Pending = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa_New);
            using HttpRequestMessage httpRequestMessage_Pending = new(HttpMethod.Post, "node/heartbeat?wait=0") { Content = Json(NewHeartbeatRequest("0.1.0")) };
            httpRequestMessage_Pending.Headers.Authorization = new("Bearer", sessionToken_Pending);
            using HttpResponseMessage httpResponseMessage_Pending = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Pending);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Pending.StatusCode);
            NodeErrorResult? nodeErrorResult_Pending = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Pending.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Pending!.Code);

            // A key older than 30 days answers the heartbeat with 401 while the rotation route accepts it.
            using ECDsa eCDsa_Old = NewNodeKey();
            Guid nodeId_Old = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Desktop", eCDsa_Old);
            string sessionToken_Old = await SessionTokenAsync(nodeWebAPIHost, nodeId_Old, eCDsa_Old);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET key_created_at = now() - interval '31 days' WHERE id = '{nodeId_Old}'");

            using HttpRequestMessage httpRequestMessage_Old = new(HttpMethod.Post, "node/heartbeat?wait=0") { Content = Json(NewHeartbeatRequest("0.1.0")) };
            httpRequestMessage_Old.Headers.Authorization = new("Bearer", sessionToken_Old);
            using HttpResponseMessage httpResponseMessage_Old = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Old);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Old.StatusCode);
            NodeErrorResult? nodeErrorResult_Old = Core.Convert.ToDiGi<NodeErrorResult>(await httpResponseMessage_Old.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidSignature, nodeErrorResult_Old!.Code);

            using ECDsa eCDsa_Newer = NewNodeKey();
            string challenge_Old = await ChallengeAsync(nodeWebAPIHost, nodeId_Old);
            byte[]? bytes_Old = DiGi.Node.Query.KeyRotationSignatureBytes(nodeId_Old, challenge_Old, PublicKeyOf(eCDsa_Newer));
            NodeKeyRotateRequest nodeKeyRotateRequest_Old = new(PublicKeyOf(eCDsa_Newer), NodeKeyKind.Software, challenge_Old, SignatureOf(eCDsa_Old, bytes_Old), SignatureOf(eCDsa_Newer, bytes_Old));
            using HttpRequestMessage httpRequestMessage_RotateOld = new(HttpMethod.Post, "node/key/rotate") { Content = Json(nodeKeyRotateRequest_Old) };
            httpRequestMessage_RotateOld.Headers.Authorization = new("Bearer", sessionToken_Old);
            using HttpResponseMessage httpResponseMessage_RotateOld = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_RotateOld);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_RotateOld.StatusCode);
        }

        /// <summary>
        /// Proves the two requests of 04 §3.1 and 15 §3.1 in the answer: a fresh machine that shares nothing and reports <c>acceptSharedJobs</c> true is asked for its signed consent (<c>consentRequested</c>), while reporting false asks for nothing; and a heartbeat whose <c>specificationHash</c> is not the hash of the stored specification is asked for the specification (<c>specificationRequested</c>), while the right hash answers false.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_ConsentAndSpecificationRequested()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            // The machine says yes while the server holds no: the signed consent is asked for, and the wrong
            // specification hash asks for the specification.
            NodeHeartbeatSettings nodeHeartbeatSettings_Yes = new(null, null, false, false, true, true);
            NodeHeartbeatResult? nodeHeartbeatResult_Yes = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0", "not-the-hash", null, nodeHeartbeatSettings_Yes);
            Assert.True(nodeHeartbeatResult_Yes!.ConsentRequested);
            Assert.True(nodeHeartbeatResult_Yes.SpecificationRequested);

            // With sharing off nothing is asked.
            NodeHeartbeatSettings nodeHeartbeatSettings_No = new(null, null, false, false, false, true);
            NodeHeartbeatResult? nodeHeartbeatResult_No = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0", "not-the-hash", null, nodeHeartbeatSettings_No);
            Assert.False(nodeHeartbeatResult_No!.ConsentRequested);

            // A report carrying the specification stores it and is still asked, for its hash was wrong.
            NodeSpecification nodeSpecification = new(null, null, null, null, null, 26100, null, null, null, null);
            NodeHeartbeatResult? nodeHeartbeatResult_Stored = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0", "not-the-hash", nodeSpecification, nodeHeartbeatSettings_No);
            Assert.True(nodeHeartbeatResult_Stored!.SpecificationRequested);

            // The hash of the stored specification answers the question.
            DiGi.Node.Classes.Node? node = await nodeWebAPIHost.Converter.NodeAsync(nodeId);
            Assert.NotNull(node);
            string? specificationHash = DiGi.Node.Query.SpecificationHash(node!.Specification);
            Assert.NotNull(specificationHash);
            NodeHeartbeatResult? nodeHeartbeatResult_Hashed = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0", specificationHash, null, nodeHeartbeatSettings_No);
            Assert.False(nodeHeartbeatResult_Hashed!.SpecificationRequested);
        }

        /// <summary>
        /// Proves that "Stop now" reaches the machine through its heartbeat (04 §5.1): a stopped job goes straight to <c>Canceled</c> without a cancel request, so it is answered only to the machine that lists it as held, with the reason <c>StoppedByOperator</c>; before the stop the same list is answered with no cancellation.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_StoppedHeldJobIsCancelled()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);

            (Guid packageId, string _) = await InsertTestPackageAsync(npgsqlConnection, Guid.NewGuid().ToByteArray(), null, false);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            NodeJobClaimResult nodeJobClaimResult = await ClaimAsync(nodeWebAPIHost, sessionToken);
            Assert.Equal(jobId, nodeJobClaimResult.JobId);

            NodeHeldJob nodeHeldJob = new(jobId, nodeJobClaimResult.ClaimId);
            NodeHeartbeatResult nodeHeartbeatResult_Running = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0", null, null, null, [nodeHeldJob]);
            Assert.Empty(nodeHeartbeatResult_Running.NodeJobCancellations ?? []);

            NodeStopResult nodeStopResult = await DiGi.Node.PostgreSQL.Modify.StopNodePackageAsync(npgsqlConnection, packageId, "The fact proves that a stop reaches the heartbeat.");
            Assert.Equal(NodeTransitionOutcome.Done, nodeStopResult.Outcome);

            NodeHeartbeatResult nodeHeartbeatResult_Stopped = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0", null, null, null, [nodeHeldJob]);
            NodeJobCancellation nodeJobCancellation = Assert.Single(nodeHeartbeatResult_Stopped.NodeJobCancellations ?? []);
            Assert.Equal(jobId, nodeJobCancellation.JobId);
            Assert.Equal(NodeJobReason.StoppedByOperator, nodeJobCancellation.Reason);

            // A machine that no longer lists the job has nothing left to stop.
            NodeHeartbeatResult nodeHeartbeatResult_Dropped = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0");
            Assert.Empty(nodeHeartbeatResult_Dropped.NodeJobCancellations ?? []);
        }

        /// <summary>
        /// Proves that a standing condition does not make a machine ask in a loop (04 §3.3): a tray below the minimum version that lets its heartbeat be held 2 seconds is answered only when the hold ends, with <c>Code</c> <c>UpdateRequired</c>.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_StandingConditionIsHeld()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            string path = Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration);
            try
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true, \"MinimumVersion\": \"99.0.0\" }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

                Stopwatch stopwatch = Stopwatch.StartNew();
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=2") { Content = Json(NewHeartbeatRequest("0.1.0")) };
                httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                stopwatch.Stop();
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                NodeHeartbeatResult? nodeHeartbeatResult = Core.Convert.ToDiGi<NodeHeartbeatResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.NotNull(nodeHeartbeatResult);
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.UpdateRequired, nodeHeartbeatResult!.Code);
                Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(1.5), $"The answer arrived {stopwatch.Elapsed} after the request.");
            }
            finally
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": true }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
            }
        }

        /// <summary>
        /// Proves that a display name outside the rule of the machine name (04 §2.1 rule 2) - a control character, or more than 100 characters - does not fail the heartbeat: it is dropped, and the machine name is used.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_InvalidDisplayNameIsDropped()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            string[] displayNames = ["Stu\0dio", new string('a', 101)];
            foreach (string displayName in displayNames)
            {
                NodeHeartbeatRequest nodeHeartbeatRequest = new("0.1.0", null, null, null, null, displayName, NodeState.Idle, NodeBusyReason.Undefined, true, null, null, null, null, null, null, null, null, null, null);
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=0") { Content = Json(nodeHeartbeatRequest) };
                httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
                NodeHeartbeatResult? nodeHeartbeatResult = Core.Convert.ToDiGi<NodeHeartbeatResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
                Assert.NotNull(nodeHeartbeatResult);
                Assert.Equal("Laptop", nodeHeartbeatResult!.DisplayName);

                DiGi.Node.Classes.Node? node = await nodeWebAPIHost.Converter.NodeAsync(nodeId);
                Assert.NotNull(node);
                Assert.Null(node!.DisplayName);
            }
        }

        /// <summary>
        /// Proves that the job route itself wakes the machine (04 §3.3): a heartbeat held by a machine that is ready is answered with <c>jobAvailable</c> true within one second of <c>POST node/user/jobs</c> naming it, with no wake of the fact's own.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_JobRouteWakesHeldHeartbeat()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "WakeFact", "1.0.0", null, null, null, null);

            Task<(HttpStatusCode StatusCode, NodeHeartbeatResult? NodeHeartbeatResult)> task = await HoldClaimableHeartbeatAsync(nodeWebAPIHost, nodeId, sessionToken);

            Stopwatch stopwatch = Stopwatch.StartNew();
            using HttpResponseMessage httpResponseMessage = await PostJobAsync(nodeWebAPIHost, SessionOf(nodeWebAPIHost, nodeUser), packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            (HttpStatusCode statusCode, NodeHeartbeatResult? nodeHeartbeatResult) = await task.WaitAsync(TimeSpan.FromSeconds(5));
            stopwatch.Stop();

            Assert.Equal(HttpStatusCode.OK, statusCode);
            Assert.True(nodeHeartbeatResult!.JobAvailable);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"The answer arrived {stopwatch.Elapsed} after the job was sent.");
        }

        /// <summary>
        /// Proves D39 for the machine list: a machine whose heartbeat is being held stays <c>Available</c> however long ago it was last written as seen, and the same age without a held heartbeat does not.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_HeldMachineStaysAvailable()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);

            async Task<NodeStatus> StatusAsync()
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/nodes", token);
                return Assert.Single((await ReadAsync<NodeOverviewsResult>(httpResponseMessage)).NodeOverviews!).Status;
            }

            string age = $"UPDATE node.node SET last_seen_at = now() - interval '2 minutes' WHERE id = '{nodeId}'";

            Task<(HttpStatusCode StatusCode, NodeHeartbeatResult? NodeHeartbeatResult)> task = await HoldClaimableHeartbeatAsync(nodeWebAPIHost, nodeId, sessionToken);
            await ExecuteAsync(npgsqlConnection, age);
            NodeStatus nodeStatus_Held = await StatusAsync();

            nodeWebAPIHost.HeartbeatSignal.Wake(nodeId);
            Assert.Equal(HttpStatusCode.OK, (await task.WaitAsync(TimeSpan.FromSeconds(5))).StatusCode);
            await ExecuteAsync(npgsqlConnection, age);
            NodeStatus nodeStatus_NotHeld = await StatusAsync();

            Assert.Equal(NodeStatus.Available, nodeStatus_Held);
            Assert.NotEqual(NodeStatus.Available, nodeStatus_NotHeld);
        }

        /// <summary>
        /// Proves the members of the heartbeat answer that carry settings and versions (04 §3.3): the problem report address, the minimum Windows build and the version rules of <c>Node.json</c>, the durations of the lease and of the resume window, the key list serial and the event serial, which grows when the machine gets an event.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_CarriesSettingsAndVersions()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);

            try
            {
                await WriteAlarmNodeConfigurationAsync("\"ProblemReportAddress\": \"problems@example.com\", \"MinimumWindowsBuild\": 19045, \"MinimumVersion\": \"0.0.1\", \"NextMinimumVersion\": \"9.0.0\", \"NextMinimumVersionAt\": \"2120-01-01T00:00:00+00:00\"");

                NodeHeartbeatResult nodeHeartbeatResult = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0");

                Assert.Equal(("problems@example.com", 19045, "0.0.1", "9.0.0"), (nodeHeartbeatResult.ProblemReportAddress, nodeHeartbeatResult.MinimumWindowsBuild, nodeHeartbeatResult.MinimumVersion, nodeHeartbeatResult.NextMinimumVersion));
                Assert.Equal(new DateTimeOffset(2120, 1, 1, 0, 0, 0, TimeSpan.Zero), nodeHeartbeatResult.NextMinimumVersionAt);
                Assert.Null(nodeHeartbeatResult.LatestVersion);
                Assert.Null(nodeHeartbeatResult.Code);
                Assert.Equal((120, 600, 86400, 0), (nodeHeartbeatResult.LeaseSeconds, nodeHeartbeatResult.ResumeWindowSeconds, nodeHeartbeatResult.ResumeLimitSeconds, (int)nodeHeartbeatResult.KeyListSerial));

                await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.NodePaired, NodeEventSeverity.Security, 120, nodeId);
                Assert.True((await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0")).EventSerial > nodeHeartbeatResult.EventSerial);

                // The version and the serial of the key list come from the folder of the releases.
                string directory_Releases = TemporaryDirectory();
                System.IO.File.WriteAllText(System.IO.Path.Combine(directory_Releases, Constants.FileName.NodeRelease), Core.Convert.ToSystem_String(new NodeRelease("0.1.5", null, 1, null, null)));
                string content = System.Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Core.Convert.ToSystem_String(new PackageKeyList(3, null, null, []))!));
                System.IO.File.WriteAllText(System.IO.Path.Combine(directory_Releases, Constants.FileName.KeyList), Core.Convert.ToSystem_String(new NodeSignedContent(content, new PackageSignature(NodeSignatureAlgorithm.EcdsaP256Sha256, "current", "value"))));
                await WriteAlarmNodeConfigurationAsync($"\"ReleasesDirectory\": {System.Text.Json.JsonSerializer.Serialize(directory_Releases)}");

                NodeHeartbeatResult nodeHeartbeatResult_Release = await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0");
                Assert.Equal(("0.1.5", 3), (nodeHeartbeatResult_Release.LatestVersion, nodeHeartbeatResult_Release.KeyListSerial));
            }
            finally
            {
                await RestoreAlarmNodeConfigurationAsync();
            }
        }

        /// <summary>
        /// Proves 15 §3.1 for the <c>acceptSharedJobs</c> of a heartbeat: reporting true never switches sharing on, keeps it on where it is, and reporting false switches it off.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeHeartbeatController_AcceptSharedJobsOnlyTurnsOff()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);

            async Task<string?> ReportAsync(bool acceptSharedJobs)
            {
                await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0", null, null, new NodeHeartbeatSettings(null, null, false, false, acceptSharedJobs, true));
                return await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND accept_shared_jobs");
            }

            Assert.Equal("0", await ReportAsync(true));

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET accept_shared_jobs = TRUE WHERE id = '{nodeId}'");
            Assert.Equal("1", await ReportAsync(true));
            Assert.Equal("0", await ReportAsync(false));
            Assert.Equal("0", await ReportAsync(true));
        }

        /// <summary>
        /// Proves that an ignored minimum is not silent (D91): a <c>minimumVersion</c> above the newest release writes an error naming it to the log.
        /// </summary>
        [Fact]
        public void NodeServiceState_IgnoredMinimumIsLogged()
        {
            string directory = TemporaryDirectory();
            string directory_Releases = Path.Combine(directory, "releases");
            Directory.CreateDirectory(directory_Releases);
            NodeRelease nodeRelease = new("1.0.0", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 1234, new string('a', 64), "Setup.exe");
            File.WriteAllText(Path.Combine(directory_Releases, DiGi.Node.WebAPI.Constants.FileName.NodeRelease), Core.Convert.ToSystem_String(nodeRelease));
            WriteNodeConfigurationMinimum(directory, "99.0.0", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            string? directory_Before = DiGi.Serilog.Settings.LoggerManager.Directory;
            string directory_Log = TemporaryDirectory();
            try
            {
                DiGi.Serilog.Settings.LoggerManager.Directory = directory_Log;
                Assert.Null(new DiGi.Node.WebAPI.Classes.NodeServiceState(directory).NodeConfiguration.MinimumVersion);
            }
            finally
            {
                // The sink holds its file open, so it is closed while the directory still points at it.
                DiGi.Serilog.Settings.LoggerManager.GetLogger(typeof(DiGi.Node.WebAPI.Modify).Assembly)?.Dispose();
                DiGi.Serilog.Settings.LoggerManager.Directory = directory_Before;
            }

            string text = string.Concat(Directory.GetFiles(directory_Log, "*.txt", SearchOption.AllDirectories).Select(File.ReadAllText));
            Assert.Contains("[ERR]", text);
            Assert.Contains("minimumVersion 99.0.0 is above the newest release 1.0.0", text);
        }

        /// <summary>
        /// Holds the heartbeat of a machine that is ready to claim, with the report that keeps it so.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="nodeId">The machine.</param>
        /// <param name="sessionToken">The session token of the machine.</param>
        /// <returns>The request that is being held.</returns>
        private static async Task<Task<(HttpStatusCode StatusCode, NodeHeartbeatResult? NodeHeartbeatResult)>> HoldClaimableHeartbeatAsync(NodeWebAPIHost nodeWebAPIHost, Guid nodeId, string sessionToken)
        {
            Task<(HttpStatusCode, NodeHeartbeatResult?)> task = SendAsync();

            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!nodeWebAPIHost.HeartbeatSignal.IsHeld(nodeId) && !task.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(20);
            }

            Assert.True(nodeWebAPIHost.HeartbeatSignal.IsHeld(nodeId) && !task.IsCompleted, "The heartbeat was not held.");
            return task;

            async Task<(HttpStatusCode, NodeHeartbeatResult?)> SendAsync()
            {
                NodeSpecification nodeSpecification = new(null, null, null, null, null, 26100, null, null, null, null);
                NodeHeartbeatRequest nodeHeartbeatRequest = new("0.1.0", null, null, 1, null, "Studio", NodeState.Idle, NodeBusyReason.Undefined, true, null, new NodeBudget(4, 4096, 10, 0), 2048, 42, null, nodeSpecification, false, 1000, 25, null);
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=10") { Content = Json(nodeHeartbeatRequest) };
                httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                string text = await httpResponseMessage.Content.ReadAsStringAsync();
                return (httpResponseMessage.StatusCode, httpResponseMessage.StatusCode == HttpStatusCode.OK ? Core.Convert.ToDiGi<NodeHeartbeatResult>(text)?.FirstOrDefault() : null);
            }
        }

        /// <summary>
        /// Builds the smallest heartbeat a tray could send: its application version and an idle, sandboxed machine.
        /// </summary>
        /// <param name="appVersion">The tray version the report announces.</param>
        /// <returns>The request.</returns>
        private static NodeHeartbeatRequest NewHeartbeatRequest(string? appVersion)
        {
            return new(appVersion, null, null, null, null, null, NodeState.Idle, NodeBusyReason.Undefined, true, null, null, null, null, null, null, null, null, null, null);
        }

        /// <summary>
        /// Sends one heartbeat of the machine and takes its answer; the call must answer 200.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="sessionToken">The session token of the machine.</param>
        /// <param name="appVersion">The tray version the report announces.</param>
        /// <param name="specificationHash">The specification hash the report carries, or null.</param>
        /// <param name="nodeSpecification">The specification the report carries, or null.</param>
        /// <param name="nodeHeartbeatSettings">The local settings the report carries, or null.</param>
        /// <param name="nodeHeldJobs">The jobs the report lists as held, or null.</param>
        /// <returns>The answer.</returns>
        private static async Task<NodeHeartbeatResult> HeartbeatAsync(NodeWebAPIHost nodeWebAPIHost, string sessionToken, string? appVersion, string? specificationHash = null, NodeSpecification? nodeSpecification = null, NodeHeartbeatSettings? nodeHeartbeatSettings = null, NodeHeldJob[]? nodeHeldJobs = null)
        {
            NodeHeartbeatRequest nodeHeartbeatRequest = new(appVersion, null, null, null, null, null, NodeState.Idle, NodeBusyReason.Undefined, true, nodeHeldJobs, null, null, null, specificationHash, nodeSpecification, null, null, null, nodeHeartbeatSettings);
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/heartbeat?wait=0") { Content = Json(nodeHeartbeatRequest) };
            httpRequestMessage.Headers.Authorization = new("Bearer", sessionToken);
            using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            NodeHeartbeatResult? nodeHeartbeatResult = Core.Convert.ToDiGi<NodeHeartbeatResult>(await httpResponseMessage.Content.ReadAsStringAsync())?.FirstOrDefault();
            Assert.NotNull(nodeHeartbeatResult);
            return nodeHeartbeatResult!;
        }

        /// <summary>
        /// Writes <c>Node.json</c> with the service on, the folder of the releases and one minimum version, at the given write time, so <c>NodeServiceState</c> reads the file again.
        /// </summary>
        /// <param name="directory">The folder of <c>Node.json</c>.</param>
        /// <param name="minimumVersion">The minimum version the file announces.</param>
        /// <param name="writeTime">The write time the file is given.</param>
        private static void WriteNodeConfigurationMinimum(string directory, string? minimumVersion, DateTime writeTime)
        {
            string path = Path.Combine(directory, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration);
            string text_MinimumVersion = minimumVersion is null ? "null" : System.Text.Json.JsonSerializer.Serialize(minimumVersion);
            File.WriteAllText(path, $"{{ \"Enabled\": true, \"ReleasesDirectory\": \"releases\", \"MinimumVersion\": {text_MinimumVersion} }}");
            File.SetLastWriteTimeUtc(path, writeTime);
        }
    }
}
