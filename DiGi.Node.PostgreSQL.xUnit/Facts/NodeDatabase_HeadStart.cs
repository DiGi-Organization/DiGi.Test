using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the claim never gives a script that reads picked files to a machine its account does not own, however the job was queued (07 §3).
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_KeepsPickedFilesOnOwnMachines()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Member = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await AddTestMemberAsync(npgsqlConnection, nodeId, nodeUser_Member);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Member, packageId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET target = {(int)NodeJobTarget.AnyAccessibleNode};");

            Assert.True(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild, jobId));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET manifest = jsonb_set(manifest, '{{Capabilities}}', '[\"{DiGi.Node.Constants.Capability.FilesReadUserPicked}\"]') WHERE id = '{packageId}';");

            Assert.False(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild, jobId));
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            Guid jobId_Owner = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Assert.Equal(jobId_Owner, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);
        }

        /// <summary>
        /// Verifies that asking about one job answers for that job only, whatever else the machine could claim.
        /// </summary>
        [MediumSkippableFact]
        public async Task HasClaimable_AsksAboutOneJob()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid packageId_Large = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.large", memoryMiB: 40000));
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId_Large = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId_Large);

            Assert.True(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild));
            Assert.True(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild, jobId));
            Assert.False(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild, jobId_Large));
            Assert.False(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild, Guid.NewGuid()));
        }

        /// <summary>
        /// Verifies that the head start goes to the first ranked machine the claim would give the new job to, lasts as long as the constant says and keeps the others out.
        /// </summary>
        [MediumSkippableFact]
        public async Task HeadStart_FirstRankedMachineThatCanClaim()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId_Young = await InsertReadyNodeAsync(npgsqlConnection, nodeUser, false);
            Guid nodeId_Second = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid nodeId_Third = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            NodeJob nodeJob = TestNodeJob(nodeUser, packageId);

            NodeJobInsertResult nodeJobInsertResult = await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.User, [nodeId_Young, nodeId_Second, nodeId_Third], null, minimumWindowsBuild: minimumWindowsBuild);

            Assert.Equal(NodeInsertOutcome.Inserted, nodeJobInsertResult.Outcome);
            Assert.Equal(nodeId_Second, nodeJobInsertResult.PreferredNodeId);

            string headStart = DiGi.Node.Constants.Duration.HeadStart.TotalSeconds.ToString(CultureInfo.InvariantCulture);
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{nodeJob.Id}' AND preferred_node_id = '{nodeId_Second}' AND preferred_until = created_at + interval '{headStart} seconds'"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET preferred_until = now() + interval '1 minute';");
            Assert.False(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId_Third, minimumWindowsBuild, nodeJob.Id));
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId_Third, testUserDirectory)).Outcome);
            Assert.Equal(nodeJob.Id, (await ClaimAsync(npgsqlConnection, nodeId_Second, testUserDirectory)).NodeJob!.Id);
        }

        /// <summary>
        /// Verifies that a new job gets no head start when no ranked machine can claim it, although they could claim an older job.
        /// </summary>
        [MediumSkippableFact]
        public async Task HeadStart_NoneWithoutAMachineThatCanClaim()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid packageId_Large = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.large", memoryMiB: 40000));
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            async Task NoHeadStartAsync(Guid packageId_Job, IReadOnlyList<Guid>? nodeIds, int? windowsBuild)
            {
                NodeJob nodeJob = TestNodeJob(nodeUser, packageId_Job);
                NodeJobInsertResult nodeJobInsertResult = await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.User, nodeIds, null, minimumWindowsBuild: windowsBuild);

                Assert.Equal(NodeInsertOutcome.Inserted, nodeJobInsertResult.Outcome);
                Assert.Null(nodeJobInsertResult.PreferredNodeId);
                Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{nodeJob.Id}' AND preferred_node_id IS NULL AND preferred_until IS NULL"));
            }

            await NoHeadStartAsync(packageId_Large, [nodeId], minimumWindowsBuild);
            await NoHeadStartAsync(packageId, [nodeId], minimumWindowsBuild + 1);
            await NoHeadStartAsync(packageId, [Guid.NewGuid()], minimumWindowsBuild);
            await NoHeadStartAsync(packageId, [], minimumWindowsBuild);
            await NoHeadStartAsync(packageId, null, minimumWindowsBuild);
        }

        /// <summary>
        /// Verifies that "Run again" takes the checkpoint over only from the account's own job of the same script version, and that the claim hands it to the machine.
        /// </summary>
        [MediumSkippableFact]
        public async Task Resume_CopiesTheCheckpoint()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid packageId_Changed = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId_Other = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Other, packageId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = {(int)NodeJobStatus.Failed}, checkpoint = '{{\"step\": 3}}';");

            async Task<(Guid JobId, string? Checkpoint)> RunAgainAsync(Guid packageId_Job, Guid resumeFromJobId)
            {
                NodeJob nodeJob = TestNodeJob(nodeUser, packageId_Job);
                Assert.Equal(NodeInsertOutcome.Inserted, (await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.User, null, null, resumeFromJobId)).Outcome);
                return (nodeJob.Id, await ScalarAsync(npgsqlConnection, $"SELECT COALESCE(checkpoint::text, 'none') FROM {TableName.Job} WHERE id = '{nodeJob.Id}'"));
            }

            (Guid jobId_Resumed, string? checkpoint) = await RunAgainAsync(packageId, jobId);
            Assert.Equal("{\"step\": 3}", checkpoint);
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId_Resumed}' AND resume_from_job_id = '{jobId}' AND checkpoint_seq = 0"));

            Assert.Equal("none", (await RunAgainAsync(packageId_Changed, jobId)).Checkpoint);
            Assert.Equal("none", (await RunAgainAsync(packageId, jobId_Other)).Checkpoint);
            Assert.Equal("none", (await RunAgainAsync(packageId, Guid.NewGuid())).Checkpoint);

            NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory);
            Assert.Equal(jobId_Resumed, nodeClaimResult.NodeJob!.Id);
            Assert.Equal("{\"step\": 3}", nodeClaimResult.NodeJob.CheckpointJson);
        }
    }
}
