using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        private const string staleLease = "claimed_at = now() - interval '121 seconds'";

        /// <summary>
        /// Verifies that the startup grace keeps silent jobs running without an event, and that a silent machine is found after it.
        /// </summary>
        [MediumSkippableFact]
        public async Task Sweep_Grace_ThenInterrupted()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (_, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET claimed_at = now() - interval '10 minutes';");

            NodeStartupGrace nodeStartupGrace = new(TimeSpan.FromHours(1));
            Assert.True(nodeStartupGrace.IsActive);
            Assert.NotNull(nodeStartupGrace.EndsAt);
            Assert.Equal(0, (await npgsqlConnection.SweepNodeJobsAsync(null, nodeStartupGrace))!.LeaseCount);
            Assert.Equal(NodeJobStatus.Claimed, (await npgsqlConnection.NodeJobAsync(jobId, nodeUser.UserId, nodeStartupGrace.EndsAt))!.Status);
            Assert.Equal("0", await EventCountAsync(npgsqlConnection, NodeEventType.JobInterrupted));

            NodeSweepResult nodeSweepResult = (await npgsqlConnection.SweepNodeJobsAsync(null, new NodeStartupGrace(TimeSpan.Zero)))!;
            Assert.Equal(1, nodeSweepResult.LeaseCount);
            Assert.False(nodeSweepResult.HasMore);
            Assert.Equal($"5,5", await JobAsync(npgsqlConnection, jobId, "status, reason"));
            Assert.Equal("5,5", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', end_status, reason) FROM {TableName.JobClaim} WHERE id = '{claimId}'"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobInterrupted));
        }

        /// <summary>
        /// Verifies that 2,500 expired leases are handled in three batches.
        /// </summary>
        [MediumSkippableFact]
        public async Task Sweep_Batches()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Job} (id, user_id, email, package_id, target, created_by, input, status, claimed_at, attempts) SELECT gen_random_uuid(), 1, 'a@example.test', '{packageId}', 2, 1, '{{}}', 3, now() - interval '121 seconds', 1 FROM generate_series(1, 2500);");

            NodeSweepResult nodeSweepResult = (await npgsqlConnection.SweepNodeJobsAsync(null, null))!;
            Assert.Equal(1000, nodeSweepResult.LeaseCount);
            Assert.True(nodeSweepResult.HasMore);
            Assert.Equal(1000, (await npgsqlConnection.SweepNodeJobsAsync(null, null))!.LeaseCount);
            nodeSweepResult = (await npgsqlConnection.SweepNodeJobsAsync(null, null))!;
            Assert.Equal(500, nodeSweepResult.LeaseCount);
            Assert.False(nodeSweepResult.HasMore);
            Assert.Equal("2500", await EventCountAsync(npgsqlConnection, NodeEventType.JobInterrupted));
        }

        /// <summary>
        /// Verifies the window after an interruption, the hand-back and cancel of a silent machine, and the account filter.
        /// </summary>
        [MediumSkippableFact]
        public async Task Sweep_Window_HandBack_AndFilter()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId_Again, _) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            (_, Guid jobId_Once, _) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, false);
            (Guid nodeId_HandBack, Guid jobId_HandBack, _) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            (_, Guid jobId_Cancel, _) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            await npgsqlConnection.HandBackNodeJobAsync(nodeId_HandBack, jobId_HandBack, nodeUser.UserId);
            await npgsqlConnection.CancelNodeJobAsync(jobId_Cancel, nodeUser.UserId, null);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET {staleLease};");

            Assert.Equal(0, (await npgsqlConnection.SweepNodeJobsAsync([nodeUser.UserId + 1], null))!.LeaseCount);
            Assert.Equal(4, (await npgsqlConnection.SweepNodeJobsAsync([nodeUser.UserId], null))!.LeaseCount);

            Assert.Equal("1,16,0", await JobAsync(npgsqlConnection, jobId_HandBack, "status, reason, attempts"));
            Assert.Equal("12,1", await JobAsync(npgsqlConnection, jobId_Cancel, "status, reason"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobHandedBack));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobCanceled));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET interrupted_at = now() - interval '11 minutes' WHERE status = 5;");
            Assert.Equal(1, (await npgsqlConnection.SweepNodeJobsAsync(null, null))!.WindowCount);
            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId_Again, "status"));
            Assert.Equal("5", await JobAsync(npgsqlConnection, jobId_Once, "status"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET interrupted_at = now() - interval '25 hours' WHERE status = 5;");
            Assert.Equal(1, (await npgsqlConnection.SweepNodeJobsAsync(null, null))!.WindowCount);
            Assert.Equal("13", await JobAsync(npgsqlConnection, jobId_Once, "status"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobExpired));
            Assert.Equal(nodeId, (await npgsqlConnection.NodeAsync(nodeId))!.Id);
        }

        /// <summary>
        /// Verifies that requests nobody answered, jobs whose package or machine is gone and jobs waiting seven days end, but not a workflow's job or one handed back recently.
        /// </summary>
        [MediumSkippableFact]
        public async Task Sweep_Waiting()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid packageId_Disabled = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId_Approval = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId_Disabled = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId_Disabled);
            Guid jobId_Gone = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid jobId_Old = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId_Workflow = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId_HandedBack = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            await ExecuteAsync(npgsqlConnection,
                $"UPDATE {TableName.Job} SET created_at = now() - interval '8 days' WHERE id IN ('{jobId_Old}', '{jobId_Workflow}', '{jobId_HandedBack}'); " +
                $"UPDATE {TableName.Job} SET workflow_id = gen_random_uuid() WHERE id = '{jobId_Workflow}'; " +
                $"UPDATE {TableName.Job} SET handed_back_at = now() - interval '1 day' WHERE id = '{jobId_HandedBack}'; " +
                $"UPDATE {TableName.Job} SET status = 6, created_at = now() - interval '25 hours' WHERE id = '{jobId_Approval}'; " +
                $"UPDATE {TableName.Package} SET disabled_at = now() WHERE id = '{packageId_Disabled}'; " +
                $"UPDATE {TableName.Node} SET revoked_at = now();");

            NodeSweepResult nodeSweepResult = (await npgsqlConnection.SweepNodeJobsAsync(null, null))!;

            Assert.Equal(1, nodeSweepResult.ApprovalCount);
            Assert.Equal(2, nodeSweepResult.UnrunnableCount);
            Assert.Equal(1, nodeSweepResult.WaitingCount);
            Assert.Equal("12,18", await JobAsync(npgsqlConnection, jobId_Approval, "status, reason"));
            Assert.Equal("12,21", await JobAsync(npgsqlConnection, jobId_Disabled, "status, reason"));
            Assert.Equal("12,4", await JobAsync(npgsqlConnection, jobId_Gone, "status, reason"));
            Assert.Equal("13,29", await JobAsync(npgsqlConnection, jobId_Old, "status, reason"));
            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId_Workflow, "status"));
            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId_HandedBack, "status"));
            Assert.Equal("3", await EventCountAsync(npgsqlConnection, NodeEventType.JobCanceled));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobExpired));
        }

        /// <summary>
        /// Verifies that "Stop now, everything" ends held jobs in one step, refuses their results, keeps waiting jobs and survives until it is lifted.
        /// </summary>
        [MediumSkippableFact]
        public async Task Stop_Everything()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            Guid jobId_Waiting = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection));
            NodePostgreSQLConverter nodePostgreSQLConverter = new(RequiredNodeConnectionData());

            Assert.Equal(NodeTransitionOutcome.Invalid, (await npgsqlConnection.StopNodeServiceAsync(" ")).Outcome);
            NodeStopResult nodeStopResult = await npgsqlConnection.StopNodeServiceAsync("fact");
            Assert.Equal(NodeTransitionOutcome.Done, nodeStopResult.Outcome);
            Assert.Equal(1, nodeStopResult.JobCount);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.StopNodeServiceAsync("fact")).Outcome);

            // Read through another converter: the stop is stored, not held in memory.
            Assert.True(await nodePostgreSQLConverter.IsNodeServiceStoppedAsync());
            Assert.Equal("12,27", await JobAsync(npgsqlConnection, jobId, "status, reason"));
            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId_Waiting, "status"));
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null)).Outcome);
            NodeTransitionResult nodeTransitionResult = await npgsqlConnection.UpdateNodeJobProgressAsync(nodeId, jobId, claimId, 1, null, null, null, null, null, 0);
            Assert.True(nodeTransitionResult.Cancel);
            Assert.Equal(NodeJobReason.StoppedByOperator, nodeTransitionResult.NodeJobReason);
            Assert.Equal(NodeClaimOutcome.ServiceStopped, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '8 days' WHERE id = '{jobId_Waiting}';");
            Assert.Equal(0, (await npgsqlConnection.SweepNodeJobsAsync(null, null))!.WaitingCount);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() WHERE id = '{jobId_Waiting}';");

            NodeStartupGrace nodeStartupGrace = new(TimeSpan.Zero);
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.ResumeNodeServiceAsync("fact", nodeStartupGrace)).Outcome);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.ResumeNodeServiceAsync("fact", nodeStartupGrace)).Outcome);
            Assert.Equal(jobId_Waiting, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);
        }

        /// <summary>
        /// Verifies that "Stop now" of one package withdraws it, ends its jobs and leaves the others running.
        /// </summary>
        [MediumSkippableFact]
        public async Task Stop_Package()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            (Guid nodeId_Other, Guid jobId_Other, Guid claimId_Other) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            Guid packageId = (await npgsqlConnection.NodeJobAsync(jobId, nodeUser.UserId))!.PackageId;
            Guid jobId_Waiting = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            Assert.Equal(NodeTransitionOutcome.NotFound, (await npgsqlConnection.StopNodePackageAsync(Guid.NewGuid(), "fact")).Outcome);
            Assert.Equal(2, (await npgsqlConnection.StopNodePackageAsync(packageId, "fact")).JobCount);

            Assert.Equal("12,27", await JobAsync(npgsqlConnection, jobId, "status, reason"));
            Assert.Equal("12,27", await JobAsync(npgsqlConnection, jobId_Waiting, "status, reason"));
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null)).Outcome);
            Assert.Equal(NodeJobStatus.Succeeded, (await npgsqlConnection.CompleteNodeJobAsync(nodeId_Other, jobId_Other, claimId_Other, "{}", null, null)).NodeJob!.Status);
            Assert.False(await npgsqlConnection.IsNodeServiceStoppedAsync());
            Assert.Equal(NodeInsertOutcome.NotFound, (await npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId), NodeJobCreator.User, null, null)).Outcome);
        }

        /// <summary>
        /// Verifies that a stop made while claims run leaves no held job behind.
        /// </summary>
        [MediumSkippableFact]
        public async Task Stop_AgainstClaims_LeavesNoHeldJob()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET preferred_threads = 2;");
            ConnectionData connectionData = RequiredNodeConnectionData();

            for (int i = 0; i < 5; i++)
            {
                for (int j = 0; j < 4; j++)
                {
                    await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
                }

                Task[] tasks = new Task[5];
                for (int j = 0; j < tasks.Length; j++)
                {
                    bool isStop = j == 2;
                    tasks[j] = Task.Run(async () =>
                    {
                        await using NpgsqlConnection npgsqlConnection_Task = await OpenAsync(connectionData);
                        if (isStop)
                        {
                            await npgsqlConnection_Task.StopNodeServiceAsync("fact");
                        }
                        else
                        {
                            await ClaimAsync(npgsqlConnection_Task, nodeId, testUserDirectory);
                        }
                    });
                }

                await Task.WhenAll(tasks);

                Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job, "status IN (2, 3, 4)"));
                await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Job}; DELETE FROM {TableName.ServiceStop};");
            }
        }

        /// <summary>
        /// Verifies that the cached user directory asks again only for accounts it has not found, and keeps the found ones.
        /// </summary>
        [MediumSkippableFact]
        public async Task UserDirectory_Cache_KeepsFoundAccounts()
        {
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            UserDirectoryCache userDirectoryCache = new(testUserDirectory);

            Assert.Equal([nodeUser.UserId], (await userDirectoryCache.ExistingUserIdsAsync([nodeUser.UserId]))!);
            Assert.Equal(nodeUser.Email, (await userDirectoryCache.TryGetUserAsync(nodeUser.UserId))!.Email);

            testUserDirectory.IsUnreadable = true;
            Assert.Equal([nodeUser.UserId], (await userDirectoryCache.ExistingUserIdsAsync([nodeUser.UserId]))!);
            Assert.Equal(nodeUser.UserId, (await userDirectoryCache.TryGetUserAsync(nodeUser.UserId))!.UserId);
            Assert.Null(await userDirectoryCache.ExistingUserIdsAsync([nodeUser.UserId, nodeUser.UserId + 1]));
            Assert.Null(await new UserDirectoryCache(testUserDirectory, TimeSpan.Zero).TryGetUserAsync(nodeUser.UserId));
        }
    }
}
