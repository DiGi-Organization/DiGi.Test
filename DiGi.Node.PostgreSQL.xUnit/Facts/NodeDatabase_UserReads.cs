using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        // The reads of an account need no row in the user database.
        private static readonly NodeUser nodeUser_Reader = new(1001, "reader@example.test");
        private static readonly NodeUser nodeUser_Stranger = new(1002, "stranger@example.test");

        // A job written as a row, so a fact chooses its status, the age of its claim and its place in the list.
        private static async Task<Guid> InsertJobRowAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, Guid packageId, NodeJobStatus nodeJobStatus, int ageSeconds = 0, int? claimAgeSeconds = null, NodeJobReason nodeJobReason = NodeJobReason.Undefined, Guid? nodeId = null, Guid? claimedNodeId = null)
        {
            Guid result = Guid.NewGuid();

            string claimedAt = claimAgeSeconds is null ? "NULL" : $"now() - interval '{claimAgeSeconds} seconds'";
            string value_NodeId = nodeId is null ? "NULL" : $"'{nodeId}'";
            string value_ClaimedNodeId = claimedNodeId is null ? "NULL" : $"'{claimedNodeId}'";

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Job} (id, user_id, email, package_id, target, node_id, claimed_node_id, created_by, input, status, reason, claimed_at, created_at) VALUES ('{result}', {nodeUser.UserId}, '{nodeUser.Email}', '{packageId}', {(int)(nodeId is null ? NodeJobTarget.OwnNodes : NodeJobTarget.Node)}, {value_NodeId}, {value_ClaimedNodeId}, 1, '{{}}', {(int)nodeJobStatus}, {(int)nodeJobReason}, {claimedAt}, now() - interval '{ageSeconds} seconds');");

            return result;
        }

        private static async Task AddGrantAsync(NpgsqlConnection npgsqlConnection, Guid nodeId, NodeUser nodeUser, bool isAccepted = true, bool isRevoked = false)
        {
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.NodeAccess} (id, node_id, user_id, email, role, accepted_at, revoked_at, allow_user_packages) VALUES (gen_random_uuid(), '{nodeId}', {nodeUser.UserId}, '{nodeUser.Email}', {(int)NodeAccessRole.Member}, {(isAccepted ? "now()" : "NULL")}, {(isRevoked ? "now()" : "NULL")}, TRUE);");
        }

        /// <summary>
        /// Verifies that an account reads the machines it owns and the ones shared with it, oldest first, with its own grant on each, and no removed machine, ended or unaccepted grant.
        /// </summary>
        [MediumSkippableFact]
        public async Task UserMachines_ListsOwnAndShared()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Assert.Empty((await npgsqlConnection.NodeUserMachineResultsAsync(nodeUser_Reader.UserId))!);

            Guid nodeId_Own = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Reader);
            Guid nodeId_Shared = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Stranger);
            Guid nodeId_Removed = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Reader);
            Guid nodeId_Unaccepted = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Stranger);
            Guid nodeId_Ended = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Stranger);
            await InsertTestNodeAsync(npgsqlConnection, nodeUser_Stranger);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET created_at = now() - interval '2 days' WHERE id = '{nodeId_Shared}';");
            await AddGrantAsync(npgsqlConnection, nodeId_Shared, nodeUser_Reader);
            await AddGrantAsync(npgsqlConnection, nodeId_Unaccepted, nodeUser_Reader, isAccepted: false);
            await AddGrantAsync(npgsqlConnection, nodeId_Ended, nodeUser_Reader, isRevoked: true);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET revoked_at = now() WHERE id = '{nodeId_Removed}'; UPDATE {TableName.NodeAccess} SET is_default = TRUE WHERE node_id = '{nodeId_Own}' AND user_id = {nodeUser_Reader.UserId};");

            List<NodeUserMachineResult> nodeUserMachineResults = (await npgsqlConnection.NodeUserMachineResultsAsync(nodeUser_Reader.UserId))!;

            Assert.Equal([nodeId_Shared, nodeId_Own], nodeUserMachineResults.Select(x => x.Node.Id));

            NodeUserMachineResult nodeUserMachineResult_Shared = nodeUserMachineResults[0];
            Assert.Equal(NodeAccessRole.Member, nodeUserMachineResult_Shared.Role);
            Assert.False(nodeUserMachineResult_Shared.IsDefault);
            Assert.True(nodeUserMachineResult_Shared.AllowUserPackages);
            Assert.False(nodeUserMachineResult_Shared.AllowWrite);
            Assert.Equal(nodeUser_Stranger.UserId, nodeUserMachineResult_Shared.Node.UserId);

            NodeUserMachineResult nodeUserMachineResult_Own = nodeUserMachineResults[1];
            Assert.Equal(NodeAccessRole.Owner, nodeUserMachineResult_Own.Role);
            Assert.True(nodeUserMachineResult_Own.IsDefault);
            Assert.True(nodeUserMachineResult_Own.AllowWrite);
            Assert.Equal(0, nodeUserMachineResult_Own.QueuedJobs);
            Assert.Empty(nodeUserMachineResult_Own.NodeJobs);

            Assert.Null(await ((NpgsqlConnection?)null).NodeUserMachineResultsAsync(nodeUser_Reader.UserId));
        }

        /// <summary>
        /// Verifies that a machine carries the number of queued jobs that name it and the jobs it holds, of every account, with a stale claim read as interrupted outside the startup grace.
        /// </summary>
        [MediumSkippableFact]
        public async Task UserMachines_QueuedAndHeldJobs()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid nodeId = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Reader);
            Guid nodeId_Idle = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Reader);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);

            await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Queued, nodeId: nodeId);
            await InsertJobRowAsync(npgsqlConnection, nodeUser_Stranger, packageId, NodeJobStatus.Queued, nodeId: nodeId);
            await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Queued);
            Guid jobId_Running = await InsertJobRowAsync(npgsqlConnection, nodeUser_Stranger, packageId, NodeJobStatus.Running, claimAgeSeconds: 0, claimedNodeId: nodeId);
            Guid jobId_Stale = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Claimed, claimAgeSeconds: 121, claimedNodeId: nodeId);
            Guid jobId_Cancel = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.CancelRequested, claimAgeSeconds: 0, claimedNodeId: nodeId);
            Guid jobId_Interrupted = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Interrupted, claimAgeSeconds: 500, claimedNodeId: nodeId);
            Guid jobId_Succeeded = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Succeeded, claimAgeSeconds: 0, claimedNodeId: nodeId);

            // Each held job reserves its own amount, so a sum shows which of them were counted.
            foreach ((Guid jobId_Reserving, int threads, int memoryMiB) in new[] { (jobId_Running, 1, 100), (jobId_Stale, 2, 200), (jobId_Cancel, 4, 400), (jobId_Interrupted, 8, 800), (jobId_Succeeded, 16, 1600) })
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET reserved_threads = {threads}, reserved_memory_mib = {memoryMiB} WHERE id = '{jobId_Reserving}';");
            }

            List<NodeUserMachineResult> nodeUserMachineResults = (await npgsqlConnection.NodeUserMachineResultsAsync(nodeUser_Reader.UserId))!;
            NodeUserMachineResult nodeUserMachineResult = nodeUserMachineResults.Single(x => x.Node.Id == nodeId);

            Assert.Equal(2, nodeUserMachineResult.QueuedJobs);
            Assert.Equal(new HashSet<Guid>([jobId_Running, jobId_Stale, jobId_Cancel, jobId_Interrupted]), nodeUserMachineResult.NodeJobs.Select(x => x.Id).ToHashSet());
            Assert.Equal(NodeJobStatus.Interrupted, nodeUserMachineResult.NodeJobs.Single(x => x.Id == jobId_Stale).Status);
            Assert.Equal(NodeJobStatus.Running, nodeUserMachineResult.NodeJobs.Single(x => x.Id == jobId_Running).Status);

            // The running and the cancelled job count; the stale claim reads as interrupted and counts as neither.
            Assert.Equal((2, 5, 500), (nodeUserMachineResult.RunningJobCount, nodeUserMachineResult.ReservedThreads, nodeUserMachineResult.ReservedMemoryMiB));

            NodeUserMachineResult nodeUserMachineResult_Idle = nodeUserMachineResults.Single(x => x.Node.Id == nodeId_Idle);
            Assert.Equal(0, nodeUserMachineResult_Idle.QueuedJobs);
            Assert.Empty(nodeUserMachineResult_Idle.NodeJobs);
            Assert.Equal((0, 0, 0), (nodeUserMachineResult_Idle.RunningJobCount, nodeUserMachineResult_Idle.ReservedThreads, nodeUserMachineResult_Idle.ReservedMemoryMiB));

            nodeUserMachineResults = (await npgsqlConnection.NodeUserMachineResultsAsync(nodeUser_Reader.UserId, DateTimeOffset.UtcNow.AddMinutes(3)))!;
            NodeUserMachineResult nodeUserMachineResult_Grace = nodeUserMachineResults.Single(x => x.Node.Id == nodeId);
            Assert.Equal(NodeJobStatus.Claimed, nodeUserMachineResult_Grace.NodeJobs.Single(x => x.Id == jobId_Stale).Status);
            Assert.Equal((3, 7, 700), (nodeUserMachineResult_Grace.RunningJobCount, nodeUserMachineResult_Grace.ReservedThreads, nodeUserMachineResult_Grace.ReservedMemoryMiB));
        }

        /// <summary>
        /// Verifies that the list holds the system scripts and the account's own, enabled only, by name, and that the manifest comes back whole.
        /// </summary>
        [MediumSkippableFact]
        public async Task UserPackages_ListsSystemAndOwnEnabled()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Assert.Empty((await npgsqlConnection.NodePackagesAsync(nodeUser_Reader.UserId))!);

            PackageManifest packageManifest = TestPackageManifest("digi.fact.b", machineRequirement: new MachineRequirement(4, 8192, 2, null, 4096, 1000, null, null));
            Guid packageId_System = await InsertTestPackageAsync(npgsqlConnection, packageManifest);
            Guid packageId_Own = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.a", PackageTrust.User), nodeUser_Reader);
            await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.c", PackageTrust.User), nodeUser_Stranger);
            Guid packageId_Disabled = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.d"));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET disabled_at = now() WHERE id = '{packageId_Disabled}';");

            List<NodePackage> nodePackages = (await npgsqlConnection.NodePackagesAsync(nodeUser_Reader.UserId))!;

            Assert.Equal([packageId_Own, packageId_System], nodePackages.Select(x => x.Id));

            NodePackage nodePackage = nodePackages[1];
            Assert.Equal(packageId_System.ToString("N"), nodePackage.Sha256);
            Assert.NotNull(nodePackage.CreatedAt);
            Assert.Null(nodePackage.DisabledAt);
            Assert.Equal("digi.fact.b", nodePackage.Manifest!.Name);
            Assert.Equal("{}", nodePackage.Manifest.ParametersJson);
            Assert.Equal(packageManifest.ToSystem_Bytes(), nodePackage.Manifest.ToSystem_Bytes());

            Assert.Null(await ((NpgsqlConnection?)null).NodePackagesAsync(nodeUser_Reader.UserId));
        }

        /// <summary>
        /// Verifies that one script is read by id when it is public or the account's own, a disabled one included, and that another account's answers as missing.
        /// </summary>
        [MediumSkippableFact]
        public async Task UserPackage_ById()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid packageId_System = await InsertTestPackageAsync(npgsqlConnection);
            Guid packageId_Own = await InsertTestPackageAsync(npgsqlConnection, nodeUser: nodeUser_Reader);
            Guid packageId_Other = await InsertTestPackageAsync(npgsqlConnection, nodeUser: nodeUser_Stranger);

            Assert.Equal(packageId_System, (await npgsqlConnection.NodePackageAsync(packageId_System, nodeUser_Reader.UserId))!.Id);
            Assert.Equal(packageId_Own, (await npgsqlConnection.NodePackageAsync(packageId_Own, nodeUser_Reader.UserId))!.Id);
            Assert.Null(await npgsqlConnection.NodePackageAsync(packageId_Other, nodeUser_Reader.UserId));
            Assert.Null(await npgsqlConnection.NodePackageAsync(Guid.NewGuid(), nodeUser_Reader.UserId));
            Assert.Null(await npgsqlConnection.NodePackageAsync(Guid.Empty, nodeUser_Reader.UserId));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET disabled_at = now() WHERE id = '{packageId_System}';");
            Assert.NotNull((await npgsqlConnection.NodePackageAsync(packageId_System, nodeUser_Reader.UserId))!.DisabledAt);
        }

        /// <summary>
        /// Verifies that the newest version of a script is the enabled one added last among the public and own rows of that name.
        /// </summary>
        [MediumSkippableFact]
        public async Task UserPackage_LatestId()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            async Task<Guid> InsertVersionAsync(string version, int ageDays, NodeUser? nodeUser = null)
            {
                Guid result = await InsertTestPackageAsync(npgsqlConnection, nodeUser: nodeUser);
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET name = 'digi.fact.latest', version = '{version}', created_at = now() - interval '{ageDays} days' WHERE id = '{result}';");
                return result;
            }

            Guid packageId_Old = await InsertVersionAsync("1.0.0", 3);
            Guid packageId_New = await InsertVersionAsync("2.0.0", 2);
            Guid packageId_Disabled = await InsertVersionAsync("3.0.0", 1);
            await InsertVersionAsync("4.0.0", 0, nodeUser_Stranger);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET disabled_at = now() WHERE id = '{packageId_Disabled}';");

            Assert.Equal(packageId_New, await npgsqlConnection.NodePackageLatestIdAsync("digi.fact.latest", nodeUser_Reader.UserId));

            Guid packageId_Own = await InsertVersionAsync("5.0.0", 0, nodeUser_Reader);
            Assert.Equal(packageId_Own, await npgsqlConnection.NodePackageLatestIdAsync("digi.fact.latest", nodeUser_Reader.UserId));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET disabled_at = now() WHERE id IN ('{packageId_Own}', '{packageId_New}', '{packageId_Old}');");
            Assert.Null(await npgsqlConnection.NodePackageLatestIdAsync("digi.fact.latest", nodeUser_Reader.UserId));
            Assert.Null(await npgsqlConnection.NodePackageLatestIdAsync("digi.fact.missing", nodeUser_Reader.UserId));
            Assert.Null(await npgsqlConnection.NodePackageLatestIdAsync(" ", nodeUser_Reader.UserId));
        }

        /// <summary>
        /// Verifies that the last lines of a job's log are read, oldest first, and no line of another job.
        /// </summary>
        [MediumSkippableFact]
        public async Task JobLogLines_LastOnesOldestFirst()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Running);
            Guid jobId_Other = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Running);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.JobLog} (job_id, seq, at, level, message) SELECT '{jobId}', s, now(), 0, 'line ' || s FROM generate_series(1, 250) s; INSERT INTO {TableName.JobLog} (job_id, seq, at, level, message) VALUES ('{jobId_Other}', 1000, now(), 0, 'other');");

            Assert.Equal(["line 248", "line 249", "line 250"], (await npgsqlConnection.NodeJobLogLinesAsync(jobId, 3))!);

            List<string> strings = (await npgsqlConnection.NodeJobLogLinesAsync(jobId))!;
            Assert.Equal(200, strings.Count);
            Assert.Equal("line 51", strings[0]);
            Assert.Equal("line 250", strings[^1]);

            Assert.Empty((await npgsqlConnection.NodeJobLogLinesAsync(Guid.NewGuid()))!);
            Assert.Empty((await npgsqlConnection.NodeJobLogLinesAsync(Guid.Empty))!);
            Assert.Empty((await npgsqlConnection.NodeJobLogLinesAsync(jobId, 0))!);
        }

        /// <summary>
        /// Verifies that a request id finds the job of its own account only.
        /// </summary>
        [MediumSkippableFact]
        public async Task JobIdByRequestId_OwnAccountOnly()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid requestId = Guid.NewGuid();
            NodeJob nodeJob = TestNodeJob(nodeUser_Reader, packageId, requestId: requestId);
            Assert.Equal(NodeInsertOutcome.Inserted, (await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.User, null, null)).Outcome);

            Assert.Equal(nodeJob.Id, await npgsqlConnection.NodeJobIdByRequestIdAsync(nodeUser_Reader.UserId, requestId));
            Assert.Null(await npgsqlConnection.NodeJobIdByRequestIdAsync(nodeUser_Stranger.UserId, requestId));
            Assert.Null(await npgsqlConnection.NodeJobIdByRequestIdAsync(nodeUser_Reader.UserId, Guid.NewGuid()));
            Assert.Null(await npgsqlConnection.NodeJobIdByRequestIdAsync(nodeUser_Reader.UserId, Guid.Empty));
        }

        /// <summary>
        /// Verifies that the status filter keeps the jobs that read as that status now: a stale claim is interrupted and not running, except in the startup grace.
        /// </summary>
        [MediumSkippableFact]
        public async Task Jobs_StatusFilter_UsesTheStatusAsItReads()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId_Running = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Running, 10, 0);
            Guid jobId_Running_Stale = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Running, 20, 121);
            Guid jobId_Claimed_Stale = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Claimed, 30, 121);
            Guid jobId_Interrupted = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Interrupted, 40, 500);
            Guid jobId_Queued = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Queued, 50);
            Guid jobId_Succeeded = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.Succeeded, 60);
            await InsertJobRowAsync(npgsqlConnection, nodeUser_Stranger, packageId, NodeJobStatus.Running, 0, 121);

            async Task<List<Guid>> IdsAsync(NodeJobStatus? nodeJobStatus, int count = 100, DateTimeOffset? graceEndsAt = null)
            {
                List<NodeJob> nodeJobs = (await npgsqlConnection.NodeJobsAsync(nodeUser_Reader.UserId, count, graceEndsAt, nodeJobStatus))!;
                Assert.All(nodeJobs, x => Assert.True(nodeJobStatus is null || x.Status == nodeJobStatus));
                return [.. nodeJobs.Select(x => x.Id)];
            }

            Assert.Equal([jobId_Running, jobId_Running_Stale, jobId_Claimed_Stale, jobId_Interrupted, jobId_Queued, jobId_Succeeded], await IdsAsync(null));
            Assert.Equal([jobId_Running], await IdsAsync(NodeJobStatus.Running));
            Assert.Equal([jobId_Running_Stale, jobId_Claimed_Stale, jobId_Interrupted], await IdsAsync(NodeJobStatus.Interrupted));
            Assert.Empty(await IdsAsync(NodeJobStatus.Claimed));
            Assert.Equal([jobId_Queued], await IdsAsync(NodeJobStatus.Queued));
            Assert.Equal([jobId_Succeeded], await IdsAsync(NodeJobStatus.Succeeded));

            // The count is applied after the filter: the newest job is not interrupted and does not use it up.
            Assert.Equal([jobId_Running_Stale], await IdsAsync(NodeJobStatus.Interrupted, 1));
            Assert.Equal([jobId_Running], await IdsAsync(null, 1));

            DateTimeOffset dateTimeOffset = DateTimeOffset.UtcNow.AddMinutes(3);
            Assert.Equal([jobId_Running, jobId_Running_Stale], await IdsAsync(NodeJobStatus.Running, graceEndsAt: dateTimeOffset));
            Assert.Equal([jobId_Interrupted], await IdsAsync(NodeJobStatus.Interrupted, graceEndsAt: dateTimeOffset));
        }

        /// <summary>
        /// Verifies that a job whose cancel was never confirmed is found under the status it reads as: canceled, or queued again after a hand-back.
        /// </summary>
        [MediumSkippableFact]
        public async Task Jobs_StatusFilter_FindsAStaleCancelRequest()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId_Canceled = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.CancelRequested, 10, 121);
            Guid jobId_HandedBack = await InsertJobRowAsync(npgsqlConnection, nodeUser_Reader, packageId, NodeJobStatus.CancelRequested, 20, 121, NodeJobReason.HandedBack);

            List<NodeJob> nodeJobs = (await npgsqlConnection.NodeJobsAsync(nodeUser_Reader.UserId))!;
            Assert.Equal(NodeJobStatus.Canceled, nodeJobs.Single(x => x.Id == jobId_Canceled).Status);
            Assert.Equal(NodeJobStatus.Queued, nodeJobs.Single(x => x.Id == jobId_HandedBack).Status);

            Assert.Empty((await npgsqlConnection.NodeJobsAsync(nodeUser_Reader.UserId, nodeJobStatus: NodeJobStatus.CancelRequested))!);

            Guid[] jobIds_Canceled = [.. (await npgsqlConnection.NodeJobsAsync(nodeUser_Reader.UserId, nodeJobStatus: NodeJobStatus.Canceled))!.Select(x => x.Id)];
            Guid[] jobIds_Queued = [.. (await npgsqlConnection.NodeJobsAsync(nodeUser_Reader.UserId, nodeJobStatus: NodeJobStatus.Queued))!.Select(x => x.Id)];

            Assert.Equal([jobId_Canceled], jobIds_Canceled);
            Assert.Equal([jobId_HandedBack], jobIds_Queued);
        }
    }
}
