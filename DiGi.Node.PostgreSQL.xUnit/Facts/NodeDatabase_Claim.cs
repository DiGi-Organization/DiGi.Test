using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        private const int minimumWindowsBuild = 26100;

        // A machine with 24 usable threads and a budget of 16 threads, 32 GiB and 50 GiB.
        private static async Task<Guid> InsertReadyNodeAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, bool isOld = true)
        {
            Guid result = await InsertTestNodeAsync(npgsqlConnection, nodeUser, TestNodeSpecification(), new NodeBudget(16, 32768, 50, 8));
            if (isOld)
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET created_at = now() - interval '25 hours' WHERE id = '{result}'; UPDATE {TableName.NodeAccess} SET accepted_at = now() - interval '25 hours' WHERE node_id = '{result}';");
            }

            return result;
        }

        private static async Task AddTestMemberAsync(NpgsqlConnection npgsqlConnection, Guid nodeId, NodeUser nodeUser)
        {
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.NodeAccess} (id, node_id, user_id, email, role, accepted_at, approved_at_node) VALUES (gen_random_uuid(), '{nodeId}', {nodeUser.UserId}, '{nodeUser.Email}', 2, now() - interval '25 hours', now()); UPDATE {TableName.Node} SET accept_shared_jobs = TRUE WHERE id = '{nodeId}';");
        }

        private static async Task<NodeClaimResult> ClaimAsync(NpgsqlConnection npgsqlConnection, Guid nodeId, TestUserDirectory testUserDirectory, string? jobTokenHash = null)
        {
            return await npgsqlConnection.ClaimNodeJobAsync(nodeId, jobTokenHash ?? Guid.NewGuid().ToString("N"), testUserDirectory, minimumWindowsBuild);
        }

        /// <summary>
        /// Verifies that a claim books the threads, memory and disk of the job, writes its history row and hands out the oldest job.
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_BooksTheGrant()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory, "hash");

            Assert.Equal(NodeClaimOutcome.Claimed, nodeClaimResult.Outcome);
            Assert.Equal(jobId, nodeClaimResult.NodeJob!.Id);
            Assert.Equal(NodeJobStatus.Claimed, nodeClaimResult.NodeJob.Status);
            Assert.Equal(nodeId, nodeClaimResult.NodeJob.ClaimedNodeId);
            Assert.NotNull(nodeClaimResult.NodeJob.ClaimId);
            Assert.Equal(1, nodeClaimResult.NodeJob.Attempts);
            Assert.Equal("16,4096,0,hash", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', reserved_threads, reserved_memory_mib, reserved_disk_gib, job_token_hash) FROM {TableName.Job} WHERE id = '{jobId}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.JobClaim, $"id = '{nodeClaimResult.NodeJob.ClaimId}' AND node_id = '{nodeId}' AND granted_threads = 16 AND ended_at IS NULL"));

            // All threads are booked, so the second job waits although a job slot is free.
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);
        }

        /// <summary>
        /// Verifies that claims made at the same moment by one machine never book more than its budget.
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_Concurrent_NeverOverbooksTheNode()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.large", memoryMiB: 20000));
            ConnectionData connectionData = RequiredNodeConnectionData();

            for (int i = 0; i < 5; i++)
            {
                await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Job};");
                await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
                await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
                await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

                NodeClaimResult[] nodeClaimResults = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
                {
                    await using NpgsqlConnection npgsqlConnection_Task = await OpenAsync(connectionData);
                    return await ClaimAsync(npgsqlConnection_Task, nodeId, testUserDirectory);
                })));

                // 20,000 of 32,768 MiB: one job fits, a second one never.
                Assert.Equal(1, nodeClaimResults.Count(x => x.Outcome == NodeClaimOutcome.Claimed));
                Assert.Equal("20000", await ScalarAsync(npgsqlConnection, $"SELECT sum(reserved_memory_mib) FROM {TableName.Job} WHERE status = 2"));
            }
        }

        /// <summary>
        /// Verifies that a grant takes the preferred threads up to the free ones and is never below the minimum.
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_Grant_RespectsPreferredAndMinimumThreads()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET min_threads = 6, preferred_threads = 12;");
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            Assert.Equal(NodeClaimOutcome.Claimed, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);
            Assert.Equal("12", await ScalarAsync(npgsqlConnection, $"SELECT sum(reserved_threads) FROM {TableName.Job}"));

            // 4 threads are free and the job needs 6.
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);
        }

        /// <summary>
        /// Verifies that the claim answers each case of the fit table the same way the fit routes do.
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_FitCases_MatchTheFitQuery()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET budget_threads = 100000, budget_memory_mib = 1000000, budget_disk_gib = 100000, max_concurrent_jobs = 0;");

            JsonArray jsonArray = JsonNode.Parse(File.ReadAllText(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "Node_FitCases.json")!))!.AsArray();
            Assert.NotEmpty(jsonArray);

            static string Value(JsonNode? jsonNode)
            {
                return jsonNode is null ? "NULL" : jsonNode.ToJsonString();
            }

            List<string> failures = [];
            for (int i = 0; i < jsonArray.Count; i++)
            {
                JsonObject machine = jsonArray[i]!["Machine"]!.AsObject();
                int? gpuMemoryMiB = machine["Gpus"]?.AsArray().Where(x => (bool?)x!["Direct3D12"] == true).Max(x => (int?)x!["DedicatedMemoryMiB"]);

                await ExecuteAsync(npgsqlConnection,
                    $"DELETE FROM {TableName.Job}; UPDATE {TableName.Node} SET logical_processors = {Value(machine["LogicalProcessors"])}, memory_mib = {Value(machine["MemoryMiB"])}, free_disk_gib = {Value(machine["FreeDiskGiB"])}, " +
                    $"gpu_memory_mib = {gpuMemoryMiB?.ToString(CultureInfo.InvariantCulture) ?? "NULL"}, benchmark_multi_thread = {Value(machine["BenchmarkMultiThread"])}, max_cpu_percent = {Value(machine["MaxCpuPercent"])}, " +
                    $"on_battery = {Value(machine["OnBattery"])}, run_on_battery = {Value(machine["RunOnBattery"])};");

                Guid packageId = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest($"digi.fact.fit.{i}", machineRequirement: new MachineRequirement(jsonArray[i]!["Minimum"]!.DeepClone().AsObject())));
                await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

                bool claimed = (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome == NodeClaimOutcome.Claimed;
                if (claimed != jsonArray[i]!["Fits"]!.GetValue<bool>())
                {
                    failures.Add(jsonArray[i]!["Name"]!.GetValue<string>());
                }

                await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Job}; DELETE FROM {TableName.Package};");
            }

            Assert.Empty(failures);
        }

        /// <summary>
        /// Verifies the refusals: a stopped service, a machine that is unknown or not ready, a deleted owner and an unreadable directory.
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_Refusals()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection));

            async Task<NodeClaimOutcome> OutcomeAsync()
            {
                return (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome;
            }

            async Task NotReadyAsync(string change, string undo)
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET {change};");
                Assert.Equal(NodeClaimOutcome.NotReady, await OutcomeAsync());
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET {undo};");
            }

            Assert.Equal(NodeClaimOutcome.NodeNotFound, (await ClaimAsync(npgsqlConnection, Guid.NewGuid(), testUserDirectory)).Outcome);
            await NotReadyAsync("sandbox_ok = FALSE", "sandbox_ok = TRUE");
            await NotReadyAsync("sandbox_ok = NULL", "sandbox_ok = TRUE");
            await NotReadyAsync($"os_build = {minimumWindowsBuild - 1}", $"os_build = {minimumWindowsBuild}");
            await NotReadyAsync("os_build = NULL", $"os_build = {minimumWindowsBuild}");
            await NotReadyAsync("budget_threads = NULL", "budget_threads = 16");
            await NotReadyAsync("runtime_api = NULL", "runtime_api = 1");

            testUserDirectory.IsUnreadable = true;
            Assert.Equal(NodeClaimOutcome.Unavailable, await OutcomeAsync());
            testUserDirectory.IsUnreadable = false;

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.ServiceStop} (id, stop_reason) VALUES (gen_random_uuid(), 'fact');");
            Assert.Equal(NodeClaimOutcome.ServiceStopped, await OutcomeAsync());
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ServiceStop} SET resumed_at = now();");

            await testUserDirectory.DeleteUsersAsync(nodeUser.UserId);
            Assert.Equal(NodeClaimOutcome.OwnerDeleted, await OutcomeAsync());

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET revoked_at = now();");
            Assert.Equal(NodeClaimOutcome.NodeNotFound, await OutcomeAsync());
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, "status = 1"));
        }

        /// <summary>
        /// Verifies that a member's job is claimed only with the local consent, never for a deleted account, and waits for an owner's job that fits the whole budget.
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_SharedNode_OwnerFirstAndConsent()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Member = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await AddTestMemberAsync(npgsqlConnection, nodeId, nodeUser_Member);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid packageId_Large = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("digi.fact.large", memoryMiB: 20000));
            Guid jobId_Member = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Member, packageId, nodeId);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET accept_shared_jobs = FALSE;");
            Assert.True(await npgsqlConnection.UpdateNodeHeartbeatAsync(TestNode(nodeUser, nodeId, TestNodeSpecification(), new NodeBudget(16, 32768, 50, 8), true)));
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            // An owner's job that needs more than is free, but not more than the whole budget, holds the member's job back.
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET accept_shared_jobs = TRUE, owner_jobs_first = TRUE;");
            Guid jobId_Held = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId_Large, nodeId);
            Assert.Equal(NodeClaimOutcome.Claimed, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET reserved_threads = 1 WHERE id = '{jobId_Held}';");
            Guid jobId_Waiting = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId_Large, nodeId);
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET owner_jobs_first = FALSE;");
            NodeClaimResult nodeClaimResult = await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory);
            Assert.Equal(jobId_Member, nodeClaimResult.NodeJob!.Id);

            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Job} WHERE id <> '{jobId_Waiting}';");
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Member, packageId, nodeId);
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Job} WHERE id = '{jobId_Waiting}';");
            await testUserDirectory.DeleteUsersAsync(nodeUser_Member.UserId);
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);
        }

        /// <summary>
        /// Verifies that a job naming no machine waits until the machine is older than a day, that a disputed machine gets only jobs that name it, and that the head start holds.
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_AnyMachineAgeAndHeadStart()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser, false);
            Guid nodeId_Preferred = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            NodeJob nodeJob = TestNodeJob(nodeUser, packageId);
            Assert.Equal(NodeInsertOutcome.Inserted, (await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.User, [nodeId_Preferred], null)).Outcome);

            // The head start: only the preferred machine, whatever the other one's age.
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET preferred_until = now() + interval '1 minute'; UPDATE {TableName.Node} SET created_at = now() - interval '25 hours'; UPDATE {TableName.NodeAccess} SET accepted_at = now() - interval '25 hours';");
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET preferred_until = now();");

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET created_at = now() WHERE id = '{nodeId}';");
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET created_at = now() - interval '25 hours' WHERE id = '{nodeId}'; UPDATE {TableName.NodeAccess} SET accepted_at = now() WHERE node_id = '{nodeId}';");
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NodeAccess} SET accepted_at = now() - interval '25 hours'; UPDATE {TableName.Node} SET disputed_at = now() WHERE id = '{nodeId}';");
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET disputed_at = NULL;");
            Assert.Equal(nodeJob.Id, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);
        }

        /// <summary>
        /// Verifies the order within one account (single jobs before workflow jobs), the hold after a hand-back and the event of a job that moved.
        /// </summary>
        [MediumSkippableFact]
        public async Task Claim_Order_HandBackAndMove()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId_Workflow = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET workflow_id = gen_random_uuid() WHERE id = '{jobId_Workflow}';");

            Assert.Equal(jobId, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);

            // Handed back by this machine: it may not take it again until the hold has passed.
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Job} WHERE id = '{jobId_Workflow}'; UPDATE {TableName.Job} SET status = 1, handed_back_at = now(), handed_back_node_id = '{nodeId}';");
            Assert.Equal(NodeClaimOutcome.NoJob, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET handed_back_at = now() - interval '901 seconds', interrupted_at = now(), claimed_node_id = gen_random_uuid();");
            Assert.Equal(jobId, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobMoved));
        }
    }
}
