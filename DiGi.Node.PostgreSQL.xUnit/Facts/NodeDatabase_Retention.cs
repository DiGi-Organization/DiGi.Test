using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.IO;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that retention deletes nothing while the settings cannot be read, rather than falling back to some period, and deletes again once they can.
        /// </summary>
        [MediumSkippableFact]
        public async Task Retention_UnreadableSettingsDeleteNothing()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 400);

            await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {TableName.Setting} RENAME COLUMN previous_value TO previous_value_fact;");
            try
            {
                Assert.Null(await npgsqlConnection.DeleteExpiredNodeDataAsync());
                Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId}'"));
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {TableName.Setting} RENAME COLUMN previous_value_fact TO previous_value;");
            }

            Assert.Equal(1, (await npgsqlConnection.DeleteExpiredNodeDataAsync())!.JobCount);
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId}'"));
        }

        private static async Task<Guid> InsertFinishedNodeJobAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, Guid packageId, int days)
        {
            Guid result = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 10, finished_at = now() - interval '{days} days' WHERE id = '{result}';");

            return result;
        }

        /// <summary>
        /// Verifies that a changed e-mail address is copied to the rows of the account, and that its waiting job is still claimed and listed.
        /// </summary>
        [MediumSkippableFact]
        public async Task Reconcile_ChangedEmail()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection));

            string email = await testUserDirectory.ChangeEmailAsync(nodeUser.UserId);
            NodeReconcileResult nodeReconcileResult = (await npgsqlConnection.ReconcileNodeAccountsAsync(testUserDirectory))!;

            Assert.Equal(0, nodeReconcileResult.MissingCount);
            Assert.Equal(email, await JobAsync(npgsqlConnection, jobId, "email"));
            Assert.Equal(email, await ScalarAsync(npgsqlConnection, $"SELECT email FROM {TableName.Node} WHERE id = '{nodeId}'"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event, $"recipient_email <> '{email}'"));
            Assert.Equal(jobId, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);
            Assert.Equal(jobId, Assert.Single((await npgsqlConnection.NodeJobsAsync(nodeUser.UserId))!).Id);
        }

        /// <summary>
        /// Verifies the three daily runs for a deleted account: marked, then released after seven days, then deleted, so that no account id column of the schema holds it.
        /// </summary>
        [MediumSkippableFact]
        public async Task Reconcile_DeletedAccount()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();

            (Guid nodeId, Guid jobId_Claimed, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            Guid nodeId_CoOwned = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid nodeId_Other = await InsertReadyNodeAsync(npgsqlConnection, nodeUser_Other);
            await AddTestMemberAsync(npgsqlConnection, nodeId_Other, nodeUser);
            await AddTestMemberAsync(npgsqlConnection, nodeId_CoOwned, nodeUser_Other);

            Guid packageId = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("Own.Script", PackageTrust.User), nodeUser);
            string contentPath = Path.GetTempFileName();
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            await ExecuteAsync(npgsqlConnection,
                $"UPDATE {TableName.Package} SET content_path = '{contentPath}' WHERE id = '{packageId}'; " +
                $"UPDATE {TableName.NodeAccess} SET role = 1 WHERE node_id = '{nodeId_CoOwned}'; " +
                $"UPDATE {TableName.NodeAccess} SET invited_by_user_id = {nodeUser.UserId}, invited_by_email = '{nodeUser.Email}' WHERE node_id = '{nodeId_Other}'; " +
                $"INSERT INTO {TableName.NotificationPreference} (user_id, preferences) VALUES ({nodeUser.UserId}, '{{}}'); " +
                $"INSERT INTO {TableName.Setting} (key, source, user_id, value) VALUES ('retention.jobDays', 3, {nodeUser.UserId}, 60); " +
                $"INSERT INTO {TableName.Pairing} (device_code_hash, user_code, machine_name, public_key, key_kind, expires_at, approved_user_id, approved_email) VALUES ('hash', 'code', 'pc', 'key', 1, now() + interval '1 hour', {nodeUser.UserId}, '{nodeUser.Email}');");

            Guid workflowId = await InsertTestWorkflowAsync(npgsqlConnection, nodeUser);
            string sha256 = await InsertTestArtifactAsync(npgsqlConnection, 'a');
            await ExecuteAsync(npgsqlConnection,
                $"INSERT INTO {TableName.WorkflowStep} (workflow_id, step_id, status) VALUES ('{workflowId}', 'done', 10), ('{workflowId}', 'waiting', 1); " +
                $"INSERT INTO {TableName.ArtifactReference} (owner_user_id, sha256, role, pinned) VALUES ({nodeUser.UserId}, '{sha256}', 3, true), ({nodeUser_Other.UserId}, '{sha256}', 3, true); " +
                $"INSERT INTO {TableName.ArtifactUpload} (id, user_id, kind, sha256) VALUES ('{Guid.NewGuid()}', {nodeUser.UserId}, 1, '{sha256}');");

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("mine", "Own.Script", null, PackageTrust.User), nodeUser.UserId, 50));
            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("theirs", null, "study"), nodeUser_Other.UserId, 50));

            await testUserDirectory.DeleteUsersAsync(nodeUser.UserId);

            Assert.Equal(1, (await npgsqlConnection.ReconcileNodeAccountsAsync(testUserDirectory))!.MissingCount);
            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId, "status"));

            testUserDirectory.IsUnreadable = true;
            Assert.Null(await npgsqlConnection.ReconcileNodeAccountsAsync(testUserDirectory));
            testUserDirectory.IsUnreadable = false;

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.OrphanedAccount} SET orphaned_at = now() - interval '8 days';");
            Assert.Equal(1, (await npgsqlConnection.ReconcileNodeAccountsAsync(testUserDirectory))!.ReleasedCount);

            Assert.Equal("12,20", await JobAsync(npgsqlConnection, jobId, "status, reason"));
            Assert.Equal("12,20", await JobAsync(npgsqlConnection, jobId_Claimed, "status, reason"));
            Assert.Equal("12,20", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', end_status, reason) FROM {TableName.JobClaim} WHERE id = '{claimId}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId}' AND revoked_at IS NOT NULL"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId_CoOwned}' AND revoked_at IS NULL"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"user_id = {nodeUser.UserId} AND revoked_at IS NULL"));
            Assert.True(File.Exists(contentPath));
            Assert.Equal("12,20,0", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', status, reason, reserved_bytes) FROM {TableName.Workflow} WHERE id = '{workflowId}' AND finished_at IS NOT NULL"));
            Assert.Equal("10,12", await ScalarAsync(npgsqlConnection, $"SELECT string_agg(status::text, ',' ORDER BY step_id) FROM {TableName.WorkflowStep} WHERE workflow_id = '{workflowId}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, $"owner_user_id = {nodeUser.UserId} AND NOT pinned AND expires_at <= now()"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, $"owner_user_id = {nodeUser_Other.UserId} AND pinned AND expires_at IS NULL"));

            Assert.Equal(1, (await npgsqlConnection.ReconcileNodeAccountsAsync(testUserDirectory))!.DeletedCount);

            string columns = (await ScalarAsync(npgsqlConnection, "SELECT string_agg(table_name || ' ' || column_name, ',') FROM information_schema.columns WHERE table_schema = 'node' AND column_name LIKE '%user\\_id'"))!;
            string[] values = columns.Split(',');
            Assert.True(values.Length >= 10);
            foreach (string value in values)
            {
                string[] names = value.Split(' ');
                Assert.Equal($"{value}: 0", $"{value}: {await CountAsync(npgsqlConnection, $"node.{names[0]}", $"{names[1]} = {nodeUser.UserId}")}");
            }

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId_CoOwned}' AND user_id = {nodeUser_Other.UserId}"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId}'"));
            Assert.False(File.Exists(contentPath));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.WorkflowStep));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, $"owner_user_id = {nodeUser_Other.UserId}"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Artifact));
            Assert.Equal("theirs", await ScalarAsync(npgsqlConnection, $"SELECT string_agg(name, ',') FROM {TableName.RunSetup}"));
        }

        /// <summary>
        /// Verifies that an account that is back is unmarked and keeps its waiting job.
        /// </summary>
        [MediumSkippableFact]
        public async Task Reconcile_RestoredAccount()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection));
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.OrphanedAccount} (user_id, orphaned_at) VALUES ({nodeUser.UserId}, now() - interval '8 days');");

            NodeReconcileResult nodeReconcileResult = (await npgsqlConnection.ReconcileNodeAccountsAsync(testUserDirectory))!;

            Assert.Equal(1, nodeReconcileResult.RestoredCount);
            Assert.Equal(0, nodeReconcileResult.ReleasedCount);
            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId, "status"));
        }

        /// <summary>
        /// Verifies that finished jobs go after their period, with one notice seven days before.
        /// </summary>
        [MediumSkippableFact]
        public async Task Retention_Jobs()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId_Old = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 100);
            Guid jobId_Notice = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 85);
            Guid jobId_New = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 10);
            Guid jobId_Waiting = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '200 days' WHERE id = '{jobId_Waiting}';");

            NodeRetentionResult nodeRetentionResult = (await npgsqlConnection.DeleteExpiredNodeDataAsync())!;

            Assert.Equal(1, nodeRetentionResult.JobCount);
            Assert.Equal(1, nodeRetentionResult.NoticeCount);
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId_Old}'"));
            Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.Job, $"id IN ('{jobId_Notice}', '{jobId_New}', '{jobId_Waiting}')"));
            Assert.Equal(0, (await npgsqlConnection.DeleteExpiredNodeDataAsync())!.NoticeCount);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobDeletionUpcoming));
        }

        /// <summary>
        /// Verifies that a shorter own period keeps a job on day six, deletes it on day eight, and deletes nothing when it was taken back.
        /// </summary>
        [MediumSkippableFact]
        public async Task Retention_ShorterPeriod_StartsAfterSevenDays()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_TakenBack = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 40);
            Guid jobId_TakenBack = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser_TakenBack, packageId, 40);

            Assert.Equal(NodeSettingChangeOutcome.Conflict, (await npgsqlConnection.SetNodeSettingAsync("retention.jobDays", NodeSettingSource.User, nodeUser, 30, "fact")).Outcome);
            foreach (NodeUser nodeUser_Current in new[] { nodeUser, nodeUser_TakenBack })
            {
                Assert.Equal(NodeSettingChangeOutcome.Delayed, (await npgsqlConnection.SetNodeSettingAsync("retention.outputDays", NodeSettingSource.User, nodeUser_Current, 30, "fact")).Outcome);
            }

            Assert.Equal(NodeSettingChangeOutcome.Delayed, (await npgsqlConnection.SetNodeSettingAsync("retention.jobDays", NodeSettingSource.User, nodeUser, 30, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.Delayed, (await npgsqlConnection.SetNodeSettingAsync("retention.jobDays", NodeSettingSource.User, nodeUser_TakenBack, 30, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.Conflict, (await npgsqlConnection.ResetNodeSettingAsync("retention.outputDays", NodeSettingSource.User, nodeUser_TakenBack, "fact")).Outcome);
            await npgsqlConnection.ResetNodeSettingAsync("retention.jobDays", NodeSettingSource.User, nodeUser_TakenBack, "fact");

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Setting} SET effective_at = effective_at - interval '6 days';");
            Assert.Equal(0, (await npgsqlConnection.DeleteExpiredNodeDataAsync())!.JobCount);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Setting} SET effective_at = effective_at - interval '2 days';");
            Assert.Equal(1, (await npgsqlConnection.DeleteExpiredNodeDataAsync())!.JobCount);
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId_TakenBack}'"));
        }

        /// <summary>
        /// Verifies what else expires: events but not open decisions or unread security events, revoked machines and grants, sessions, pairings and withdrawn scripts of users.
        /// </summary>
        [MediumSkippableFact]
        public async Task Retention_Other()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Member = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid nodeId_Revoked = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid nodeId_Recent = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await AddTestMemberAsync(npgsqlConnection, nodeId, nodeUser_Member);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection, TestPackageManifest("Own.Script", PackageTrust.User), nodeUser);
            Guid packageId_System = await InsertTestPackageAsync(npgsqlConnection);

            string insertEvent = $"INSERT INTO {TableName.Event} (id, recipient_user_id, recipient_email, type, severity, actor, created_at, read_at) VALUES (gen_random_uuid(), {nodeUser.UserId}, '{nodeUser.Email}', 1,";
            await ExecuteAsync(npgsqlConnection,
                $"DELETE FROM {TableName.Event}; " +
                $"{insertEvent} 1, 1, now() - interval '91 days', NULL); " +
                $"{insertEvent} 4, 1, now() - interval '91 days', now()); " +
                $"{insertEvent} 5, 1, now() - interval '91 days', NULL); " +
                $"{insertEvent} 5, 1, now() - interval '91 days', now()); " +
                $"{insertEvent} 1, 1, now() - interval '89 days', NULL); " +
                $"UPDATE {TableName.Node} SET revoked_at = now() - interval '31 days' WHERE id = '{nodeId_Revoked}'; " +
                $"UPDATE {TableName.Node} SET revoked_at = now() - interval '29 days' WHERE id = '{nodeId_Recent}'; " +
                $"UPDATE {TableName.NodeAccess} SET revoked_at = now() - interval '31 days' WHERE user_id = {nodeUser_Member.UserId}; " +
                $"UPDATE {TableName.Package} SET disabled_at = now(); " +
                $"INSERT INTO {TableName.NodeSession} (token_hash, node_id, key_public_hash, expires_at) VALUES ('old', '{nodeId}', 'key', now() - interval '1 minute'), ('new', '{nodeId}', 'key', now() + interval '1 hour'); " +
                $"INSERT INTO {TableName.Pairing} (device_code_hash, user_code, machine_name, public_key, key_kind, expires_at) VALUES ('old', 'old', 'pc', 'key', 1, now() - interval '1 minute'), ('new', 'new', 'pc', 'key', 1, now() + interval '1 hour');");

            NodeRetentionResult nodeRetentionResult = (await npgsqlConnection.DeleteExpiredNodeDataAsync())!;

            Assert.Equal(2, nodeRetentionResult.EventCount);
            Assert.Equal(1, nodeRetentionResult.NodeCount);
            Assert.Equal(1, nodeRetentionResult.AccessCount);
            Assert.Equal(1, nodeRetentionResult.SessionCount);
            Assert.Equal(1, nodeRetentionResult.PairingCount);
            Assert.Equal(1, nodeRetentionResult.PackageCount);
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Package, $"id = '{packageId}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Package, $"id = '{packageId_System}'"));
        }
    }
}
