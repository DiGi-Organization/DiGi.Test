using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    // One fact per change that writes an event: when the event cannot be written, the change is not made.
    public partial class Facts
    {
        private static async Task AssertBoundToEventAsync(NpgsqlConnection npgsqlConnection, Func<Task> change)
        {
            string state = $"SELECT concat_ws('|', (SELECT string_agg(concat_ws(',', id, status, reason, claim_id, finished_at), ';' ORDER BY id) FROM {TableName.Job}), (SELECT count(*) FROM {TableName.Node}), (SELECT count(*) FROM {TableName.Setting}), (SELECT count(*) FROM {TableName.JobClaim} WHERE ended_at IS NOT NULL))";
            string? state_Before = await ScalarAsync(npgsqlConnection, state);

            await ExecuteAsync(npgsqlConnection,
                "CREATE OR REPLACE FUNCTION node.fact_refuse_event() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'fact'; END $$; " +
                $"CREATE TRIGGER fact_refuse_event BEFORE INSERT ON {TableName.Event} FOR EACH ROW EXECUTE FUNCTION node.fact_refuse_event();");

            try
            {
                PostgresException postgresException = await Assert.ThrowsAsync<PostgresException>(change);
                Assert.Equal("fact", postgresException.MessageText);
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, $"DROP TRIGGER fact_refuse_event ON {TableName.Event}; DROP FUNCTION node.fact_refuse_event();");
            }

            Assert.Equal(state_Before, await ScalarAsync(npgsqlConnection, state));
        }

        // Runs a change against a claimed job with its event refused.
        private static async Task AssertJobChangeBoundToEventAsync(Func<NpgsqlConnection, Guid, Guid, Guid, NodeUser, Task> change, bool start = false, bool idempotent = true)
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, idempotent);
            if (start)
            {
                await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, claimId);
            }

            await AssertBoundToEventAsync(npgsqlConnection, () => change(npgsqlConnection, nodeId, jobId, claimId, nodeUser));
        }

        /// <summary>
        /// Verifies that a job is not created without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobCreated_SameTransaction()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);

            await AssertBoundToEventAsync(npgsqlConnection, () => npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId), NodeJobCreator.User, null, null));
        }

        /// <summary>
        /// Verifies that a machine is not added without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_NodePaired_SameTransaction()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();

            await AssertBoundToEventAsync(npgsqlConnection, () => npgsqlConnection.InsertNodeAsync(TestNode(nodeUser), "key"));
        }

        /// <summary>
        /// Verifies that a setting is not stored without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_SettingChanged_SameTransaction()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();

            await AssertBoundToEventAsync(npgsqlConnection, () => npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Account, nodeUser, 5, "fact"));
        }

        /// <summary>
        /// Verifies that a shorter retention of the platform is not stored without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_RetentionShortened_SameTransaction()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection));

            await AssertBoundToEventAsync(npgsqlConnection, () => npgsqlConnection.SetNodeSettingAsync("retention.eventDays", NodeSettingSource.Platform, null, 30, "fact"));
        }

        /// <summary>
        /// Verifies that a job does not start without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobStarted_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync((x, nodeId, jobId, claimId, _) => x.StartNodeJobAsync(nodeId, jobId, claimId));
        }

        /// <summary>
        /// Verifies that a job does not succeed without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobSucceeded_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync((x, nodeId, jobId, claimId, _) => x.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null), true);
        }

        /// <summary>
        /// Verifies that a job does not fail without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobFailed_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync((x, nodeId, jobId, claimId, _) => x.FailNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Undefined, "type", "message", null, null), true);
        }

        /// <summary>
        /// Verifies that a job is not canceled without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobCanceled_SameTransaction()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            await npgsqlConnection.CancelNodeJobAsync(jobId, nodeUser.UserId, null);

            // The request writes no event; the machine's answer ends the job and does.
            await AssertBoundToEventAsync(npgsqlConnection, () => npgsqlConnection.AcknowledgeNodeJobCancellationAsync(nodeId, jobId, claimId, NodeJobReason.Undefined, null));
        }

        /// <summary>
        /// Verifies that a job is not interrupted without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobInterrupted_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync((x, nodeId, jobId, claimId, _) => x.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.Sleep, true, null), true);
        }

        /// <summary>
        /// Verifies that the sweep changes nothing when it cannot write its events.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_Sweep_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync(async (x, _, _, _, _) =>
            {
                await ExecuteAsync(x, $"UPDATE {TableName.Job} SET claimed_at = now() - interval '3 minutes';");
                await x.SweepNodeJobsAsync(null, null);
            }, true);
        }

        /// <summary>
        /// Verifies that a job is not handed back without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobHandedBack_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync((x, nodeId, jobId, claimId, _) => x.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.HandedBack, false, null), true);
        }

        /// <summary>
        /// Verifies that a job does not expire without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobExpired_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync((x, nodeId, jobId, claimId, _) => x.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.NodeExit, false, null), true, false);
        }

        /// <summary>
        /// Verifies that a job is not resumed without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobResumed_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync((x, nodeId, jobId, claimId, _) => x.ResumeNodeJobAsync(nodeId, jobId, claimId, false, "restart"), true);
        }

        /// <summary>
        /// Verifies that a late result is not stored without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobFinishedLate_SameTransaction()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser, false);
            await npgsqlConnection.AbandonNodeJobAsync(nodeId, jobId, claimId, NodeJobReason.NodeExit, false, null);

            await AssertBoundToEventAsync(npgsqlConnection, () => npgsqlConnection.CompleteNodeJobAsync(nodeId, jobId, claimId, "{}", null, null));
        }

        /// <summary>
        /// Verifies that a job does not move to another machine without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_JobMoved_SameTransaction()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            Guid nodeId_Other = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 1, interrupted_at = now() - interval '11 minutes', job_token_hash = NULL;");

            await AssertBoundToEventAsync(npgsqlConnection, () => ClaimAsync(npgsqlConnection, nodeId_Other, testUserDirectory));
        }

        /// <summary>
        /// Verifies that a stop ends no job when it cannot write its events, and is not stored either.
        /// </summary>
        [MediumSkippableFact]
        public async Task Event_Stop_SameTransaction()
        {
            await AssertJobChangeBoundToEventAsync((x, _, _, _, _) => x.StopNodeServiceAsync("fact"), true);
        }

        /// <summary>
        /// Verifies that settings that cannot be read delete nothing and refuse a new job.
        /// </summary>
        [MediumSkippableFact]
        public async Task Settings_Unreadable_DeleteNothing_RefuseWork()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 100);

            await ExecuteAsync(npgsqlConnection, $"REVOKE SELECT ON {TableName.Setting} FROM CURRENT_USER;");
            try
            {
                Assert.Null(await npgsqlConnection.DeleteExpiredNodeDataAsync());
                Assert.Equal(NodeInsertOutcome.Unavailable, (await npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId), NodeJobCreator.User, null, null)).Outcome);
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, $"GRANT SELECT ON {TableName.Setting} TO CURRENT_USER;");
            }

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job));
        }

        /// <summary>
        /// Verifies that a stored period below its range counts as the smallest allowed one.
        /// </summary>
        [MediumSkippableFact]
        public async Task Retention_OutOfRange_CountsAsNearestEnd()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 31);
            await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 20);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Setting} (key, source, value) VALUES ('retention.jobDays', 1, 1);");

            Assert.Equal(1, (await npgsqlConnection.DeleteExpiredNodeDataAsync())!.JobCount);
        }
    }
}
