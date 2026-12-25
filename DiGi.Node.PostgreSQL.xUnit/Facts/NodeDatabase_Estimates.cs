using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a mapped element that needed more memory runs once more with the signed upper end, and never a third time (25 §2, D126).
        /// </summary>
        [MediumSkippableFact]
        public async Task Memory_MappedElementRunsOnceMoreWithTheUpperEnd()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET memory_max_mib = 8192; UPDATE {TableName.Job} SET workflow_id = gen_random_uuid(), element_index = 0 WHERE id = '{jobId}';");

            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.FailNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.MemoryLimit, "MemoryLimit", "4 GB were not enough", null, null);
            Assert.Equal(NodeTransitionOutcome.Done, nodeTransitionResult.Outcome);
            Assert.Equal(NodeJobStatus.Queued, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(8192, nodeTransitionResult.NodeJob.MemoryLimitMiB);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.FailNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.MemoryLimit, "MemoryLimit", "x", null, null)).Outcome);

            NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory);
            Assert.Equal(jobId, nodeClaimResult.NodeJob!.Id);
            Assert.Equal(8192, nodeClaimResult.NodeJob.MemoryLimitMiB);

            nodeTransitionResult = await npgsqlConnection.FailNodeJobAsync(nodeId, jobId, nodeClaimResult.NodeJob.ClaimId!.Value, NodeJobReason.MemoryLimit, "MemoryLimit", "8 GB were not enough", null, null);
            Assert.Equal(NodeJobStatus.Failed, nodeTransitionResult.NodeJob!.Status);
            Assert.Equal(NodeJobReason.MemoryLimit, nodeTransitionResult.NodeJob.Reason);
        }

        /// <summary>
        /// Verifies that a job fails at once when no machine of the account gives the upper end, and that a job outside a workflow is left to the user.
        /// </summary>
        [MediumSkippableFact]
        public async Task Memory_JobFailsWithoutAnotherRun()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);

            // Mapped, but no machine gives the upper end; and not mapped, so it is left to the user.
            foreach ((int memoryMaxMiB, bool isMapped) in new[] { (65536, true), (8192, false) })
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET memory_max_mib = {memoryMaxMiB};");
                Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
                NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory);
                Assert.Equal(jobId, nodeClaimResult.NodeJob!.Id);
                if (isMapped)
                {
                    await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET workflow_id = gen_random_uuid(), element_index = 0 WHERE id = '{jobId}';");
                }

                NodeTransitionResult nodeTransitionResult = await npgsqlConnection.FailNodeJobAsync(nodeId, jobId, nodeClaimResult.NodeJob.ClaimId!.Value, NodeJobReason.MemoryLimit, "MemoryLimit", "not enough", null, null);

                Assert.Equal(NodeJobStatus.Failed, nodeTransitionResult.NodeJob!.Status);
            }
        }

        /// <summary>
        /// Verifies that the measures of an estimate are the caller's own, that another account's jobs never change them, that the operator's percentile covers all accounts, and that a stored estimate is read back (25 §2 and §3.2).
        /// </summary>
        [MediumSkippableFact]
        public async Task Estimate_MeasuresAreTheCallersOwn()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.estimate"));

            async Task CompleteAsync(NodeUser nodeUser_Job, int count, double cpuSeconds, int peakMemoryMiB)
            {
                Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser_Job);
                for (int i = 0; i < count; i++)
                {
                    Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Job, packageId, nodeId);
                    NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory);
                    Guid claimId = nodeClaimResult.NodeJob!.ClaimId!.Value;
                    await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, claimId);
                    Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, new NodeJobMeasures(peakMemoryMiB, cpuSeconds, 4, 100, 200, null, 2000, 50))).Outcome);
                }
            }

            await CompleteAsync(nodeUser, 3, 12.5, 1000);
            List<NodeRunMeasure> nodeRunMeasures = (await npgsqlConnection.NodeRunMeasuresAsync(nodeUser.UserId, "digi.fact.estimate", "1.0.0"))!;
            Assert.Equal(3, nodeRunMeasures.Count);

            await CompleteAsync(nodeUser_Other, 2, 900, 3000);
            nodeRunMeasures = (await npgsqlConnection.NodeRunMeasuresAsync(nodeUser.UserId, "digi.fact.estimate", "1.0.0"))!;
            Assert.Equal(3, nodeRunMeasures.Count);
            Assert.All(nodeRunMeasures, x => Assert.Equal(12.5, x.CpuSeconds));
            Assert.All(nodeRunMeasures, x => Assert.Equal(2000, x.SpeedSingle));
            Assert.Empty((await npgsqlConnection.NodeRunMeasuresAsync(nodeUser.UserId, "digi.fact.estimate", "2.0.0"))!);

            NodeAdminPackage nodeAdminPackage = Assert.Single((await npgsqlConnection.NodeAdminPackagesAsync())!);
            Assert.Equal(4096, nodeAdminPackage.MemoryLimitMiB);
            Assert.Equal(3000, nodeAdminPackage.MemoryPeakMiB);
            Assert.Equal(5, nodeAdminPackage.MemoryMeasureCount);

            NodeRunEstimate nodeRunEstimate = new(1, null, 300, 600, 1, "Alpha", 3, 100, 200);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET estimate = '{Core.Convert.ToSystem_String(nodeRunEstimate)}' WHERE user_id = {nodeUser.UserId};");
            List<NodeJob> nodeJobs = (await npgsqlConnection.NodeJobsAsync(nodeUser.UserId, 10))!;
            Assert.All(nodeJobs, x => Assert.Equal(600, x.Estimate!.MaximumSeconds));
        }
    }
}
