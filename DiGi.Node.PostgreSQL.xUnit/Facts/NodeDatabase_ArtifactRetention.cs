using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        // An artifact whose workflow ended some days ago, with the date that the default periods give.
        private static async Task<string> InsertReleasedArtifactAsync(NpgsqlConnection npgsqlConnection, int userId, string text, int days, NodeArtifactRole nodeArtifactRole = NodeArtifactRole.Output, bool pinned = false)
        {
            string sha256 = await InsertWorkflowArtifactAsync(npgsqlConnection, userId, text, "A.Model");
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactReference} SET role = {(int)nodeArtifactRole}, pinned = {pinned}, released_at = now() - interval '{days} days', expires_at = now() + interval '{(nodeArtifactRole == NodeArtifactRole.Intermediate ? 7 : 90) - days} days' WHERE owner_user_id = {userId} AND sha256 = '{sha256}';");
            return sha256;
        }

        /// <summary>
        /// Verifies which references go: those whose time is over, intermediate ones earlier, and never a pinned one, one a running workflow uses, or one of another account. A deleted account's go at once.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactRetention_References()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            string sha256_Over = await InsertReleasedArtifactAsync(npgsqlConnection, 1, "shared", 91);
            await InsertReleasedArtifactAsync(npgsqlConnection, 2, "shared", 89);
            string sha256_Intermediate = await InsertReleasedArtifactAsync(npgsqlConnection, 1, "intermediate", 8, NodeArtifactRole.Intermediate);
            await InsertReleasedArtifactAsync(npgsqlConnection, 1, "intermediate kept", 6, NodeArtifactRole.Intermediate);
            await InsertReleasedArtifactAsync(npgsqlConnection, 1, "pinned", 400, pinned: true);
            await InsertReleasedArtifactAsync(npgsqlConnection, 1, "used", 400);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactReference} SET expires_at = NULL WHERE sha256 = '{WorkflowHash("used")}';");
            string sha256_Deleted = await InsertReleasedArtifactAsync(npgsqlConnection, 3, "deleted account", 1);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactReference} SET expires_at = now(), released_at = NULL WHERE owner_user_id = 3;");

            List<string> sha256s = (await npgsqlConnection.DeleteExpiredNodeArtifactReferencesAsync(false))!;

            Assert.Equal(new[] { sha256_Over, sha256_Intermediate, sha256_Deleted }.Order(StringComparer.Ordinal), sha256s.Order(StringComparer.Ordinal));
            Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "owner_user_id = 1"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "owner_user_id = 2"));
            Assert.Empty((await npgsqlConnection.DeleteExpiredNodeArtifactReferencesAsync())!);
        }

        /// <summary>
        /// Verifies that a changed period counts for what is stored already: a shorter one of an account for this account only, a longer one of the platform for everybody, and that nothing goes while the settings cannot be read.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactRetention_ChangedPeriods()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            string sha256 = await InsertReleasedArtifactAsync(npgsqlConnection, 1, "a", 20);
            await InsertReleasedArtifactAsync(npgsqlConnection, 2, "a", 20);
            await InsertReleasedArtifactAsync(npgsqlConnection, 2, "b", 100);
            await ExecuteAsync(npgsqlConnection,
                $"INSERT INTO {TableName.Setting} (key, source, user_id, value) VALUES ('retention.outputDays', {(int)NodeSettingSource.User}, 1, 14); " +
                $"INSERT INTO {TableName.Setting} (key, source, value) VALUES ('retention.outputDays', {(int)NodeSettingSource.Platform}, 120), ('retention.jobDays', {(int)NodeSettingSource.Platform}, 200);");

            await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {TableName.Setting} RENAME COLUMN previous_value TO previous_value_fact;");
            try
            {
                Assert.Null(await npgsqlConnection.DeleteExpiredNodeArtifactReferencesAsync());
                Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.ArtifactReference));
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {TableName.Setting} RENAME COLUMN previous_value_fact TO previous_value;");
            }

            Assert.Equal([sha256], (await npgsqlConnection.DeleteExpiredNodeArtifactReferencesAsync())!);
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "owner_user_id = 2 AND expires_at > now() + interval '19 days'"));
        }

        /// <summary>
        /// Verifies that only artifacts of the folder that nobody holds go, with the files that have no row, and that one whose file cannot be deleted keeps its row.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactRetention_Files()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            foreach (char character in "abc")
            {
                await InsertTestArtifactAsync(npgsqlConnection, character);
            }

            string sha256_Locked = "aa" + new string('1', 62);
            string sha256_Orphan = "aa" + new string('2', 62);
            string sha256_Held = "aa" + new string('3', 62);
            await ExecuteAsync(npgsqlConnection,
                $"INSERT INTO {TableName.Artifact} (sha256, kind, stored_sha256, stored_bytes, content_bytes) VALUES ('{sha256_Locked}', 2, 'x', 1, 1), ('{sha256_Held}', 2, 'x', 1, 1); " +
                $"INSERT INTO {TableName.ArtifactReference} (owner_user_id, sha256, role) VALUES (1, '{sha256_Held}', 1);");

            List<string> sha256s = [];
            Assert.Equal(2, await npgsqlConnection.DeleteNodeArtifactsAsync("aa", [sha256_Orphan, sha256_Held, sha256_Locked], x =>
            {
                sha256s.Add(x);
                return x != sha256_Locked;
            }));

            Assert.Equal(new[] { new string('a', 64), sha256_Locked, sha256_Orphan }.Order(StringComparer.Ordinal), sha256s.Order(StringComparer.Ordinal));
            Assert.Equal("4", await CountAsync(npgsqlConnection, TableName.Artifact));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Artifact, $"sha256 = '{new string('a', 64)}'"));
        }

        /// <summary>
        /// Verifies that a commit writes from when the time counts, and that an intermediate artifact the user uploads is kept as an upload.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactRetention_UploadedAgain()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            (Guid uploadId, string sha256) = await StartTestUploadAsync(npgsqlConnection, 1, 'a');
            await SetTestPartAsync(npgsqlConnection, uploadId, 1, 1, 10);
            await CommitTestUploadAsync(npgsqlConnection, uploadId, 1, sha256, 10);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactReference} SET role = {(int)NodeArtifactRole.Intermediate}, released_at = now() - interval '6 days', expires_at = now() + interval '1 day';");

            (uploadId, _) = await StartTestUploadAsync(npgsqlConnection, 1, 'a');
            await SetTestPartAsync(npgsqlConnection, uploadId, 1, 1, 10);
            await CommitTestUploadAsync(npgsqlConnection, uploadId, 1, sha256, 10);

            await npgsqlConnection.DeleteExpiredNodeArtifactReferencesAsync();
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, $"role = {(int)NodeArtifactRole.Input} AND released_at > now() - interval '1 hour' AND expires_at > now() + interval '89 days'"));
        }

        /// <summary>
        /// Verifies that a workflow goes with its jobs and not before the period is over, that a pinned output keeps the record of its workflow or job but not the log, and that no deletion is announced for such a job.
        /// </summary>
        [MediumSkippableFact]
        public async Task Retention_WorkflowsAndPins()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            Guid workflowId = await EndedAsync();
            Guid workflowId_Pinned = await EndedAsync();
            Guid workflowId_Recent = await EndedAsync();
            await ExecuteAsync(npgsqlConnection,
                $"UPDATE {TableName.Workflow} SET finished_at = now() - interval '91 days' WHERE id <> '{workflowId_Recent}'; " +
                $"UPDATE {TableName.Job} SET finished_at = now() - interval '91 days'; " +
                $"UPDATE {TableName.ArtifactReference} SET pinned = true WHERE sha256 = '{WorkflowHash($"{workflowId_Pinned}variants0")}';");

            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 91);
            Guid jobId_Pinned = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 91);
            Guid jobId_PinnedSoon = await InsertFinishedNodeJobAsync(npgsqlConnection, nodeUser, packageId, 85);
            string sha256 = await InsertReleasedArtifactAsync(npgsqlConnection, 1, "pinned", 91, pinned: true);
            await ExecuteAsync(npgsqlConnection,
                $"UPDATE {TableName.Job} SET output_artifacts = ARRAY['{sha256}'] WHERE id IN ('{jobId_Pinned}', '{jobId_PinnedSoon}'); " +
                $"INSERT INTO {TableName.JobLog} (job_id, seq, at, level, message) SELECT id, 1, now(), 1, 'a' FROM {TableName.Job};");

            NodeRetentionResult nodeRetentionResult = (await npgsqlConnection.DeleteExpiredNodeDataAsync())!;

            Assert.Equal((1, 1, 0), (nodeRetentionResult.JobCount, nodeRetentionResult.WorkflowCount, nodeRetentionResult.NoticeCount));
            Assert.Equal("0,0,0", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', (SELECT count(*) FROM {TableName.Workflow} WHERE id = '{workflowId}'), (SELECT count(*) FROM {TableName.Job} WHERE workflow_id = '{workflowId}' OR id = '{jobId}'), (SELECT count(*) FROM {TableName.WorkflowStep} WHERE workflow_id = '{workflowId}'))"));
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.Workflow));
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.Job, "workflow_id IS NOT NULL"));
            Assert.Equal(jobId_PinnedSoon.ToString(), await ScalarAsync(npgsqlConnection, $"SELECT string_agg(job_id::text, ',') FROM {TableName.JobLog}"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactReference} SET pinned = false;");
            nodeRetentionResult = (await npgsqlConnection.DeleteExpiredNodeDataAsync())!;
            Assert.Equal((1, 1, 1), (nodeRetentionResult.JobCount, nodeRetentionResult.WorkflowCount, nodeRetentionResult.NoticeCount));

            async Task<Guid> EndedAsync()
            {
                if (await CountAsync(npgsqlConnection, TableName.Package) == "0")
                {
                    await InsertWorkflowPackagesAsync(npgsqlConnection);
                }

                Guid result = await StartServerStepWorkflowAsync(npgsqlConnection, nodeUser);
                await AdvanceServerStepAsync(npgsqlConnection, result);
                await FinishWorkflowJobsAsync(npgsqlConnection, result, "variants", "models", "A.Model");
                await AdvanceServerStepAsync(npgsqlConnection, result);
                await npgsqlConnection.StartNodeServerStepAsync(result, "result");
                await npgsqlConnection.CompleteNodeServerStepAsync(result, "result", NodeJobReason.Undefined, new Dictionary<string, List<string>>() { ["results"] = [WorkflowHash($"{result}variants0")] });
                Assert.Equal(NodeWorkflowStatus.Succeeded, (await AdvanceServerStepAsync(npgsqlConnection, result)).Status);
                return result;
            }
        }
    }
}
