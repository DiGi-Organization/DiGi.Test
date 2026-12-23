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
        private const long testQuotaBytes = 10000;

        // An upload of a file whose id is one hexadecimal digit repeated.
        private static async Task<(Guid UploadId, string Sha256)> StartTestUploadAsync(NpgsqlConnection npgsqlConnection, int userId, char character, Guid? jobId = null, Guid? claimId = null)
        {
            NodeArtifactUpload nodeArtifactUpload = new(Guid.NewGuid(), userId, jobId, claimId, jobId is null ? null : "result", "text/csv", "a.csv", NodeArtifactKind.File, new string(character, 64), [], false);
            Assert.Equal(NodeArtifactOutcome.Done, await npgsqlConnection.InsertNodeArtifactUploadAsync(nodeArtifactUpload, testQuotaBytes));

            return (nodeArtifactUpload.Id, nodeArtifactUpload.Sha256);
        }

        private static async Task<NodeArtifactOutcome> SetTestPartAsync(NpgsqlConnection npgsqlConnection, Guid uploadId, int userId, int number, long storedBytes, Guid? claimId = null, long? outputBytes = null, bool isReserved = false, List<int>? placed = null)
        {
            return await npgsqlConnection.SetNodeArtifactPartAsync(uploadId, userId, claimId, new NodeArtifactPart(number, storedBytes, storedBytes, null), () => placed?.Add(number), testQuotaBytes, isReserved, outputBytes);
        }

        private static async Task<NodeArtifactCommitResult> CommitTestUploadAsync(NpgsqlConnection npgsqlConnection, Guid uploadId, int userId, string sha256, long storedBytes, Func<bool, bool>? func_Place = null, Guid? claimId = null, DateTimeOffset? expiresAt = null, string storedSha256 = "stored")
        {
            return await npgsqlConnection.CommitNodeArtifactUploadAsync(uploadId, userId, claimId, new NodeArtifactContentResult(null, sha256, storedBytes, null, null), storedSha256, storedBytes, func_Place ?? (hasRow => !hasRow), NodeArtifactRole.Input, null, expiresAt ?? DateTimeOffset.UtcNow.AddDays(90));
        }

        /// <summary>
        /// Verifies that a database made by the version before the artifact store gets the time of the commit, and that its uploads stay.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_UploadWithoutCommitTime_IsUpgraded()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await StartTestUploadAsync(npgsqlConnection, 1, 'a');
            await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {TableName.ArtifactUpload} DROP COLUMN committed_at;");

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactUpload, "committed_at IS NULL"));
        }

        /// <summary>
        /// Verifies the parts of an upload: any order, a part sent again replaces the first and counts once, the file is placed only for a part that is taken, and another account or claim finds nothing.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactUpload_Parts()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            (Guid uploadId, _) = await StartTestUploadAsync(npgsqlConnection, 1, 'a');
            List<int> placed = [];

            Assert.Equal(NodeArtifactOutcome.Done, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 2, 6000, placed: placed));
            Assert.Equal(NodeArtifactOutcome.Done, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 1, 1000, placed: placed));
            Assert.Equal(NodeArtifactOutcome.Done, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 2, 9000, placed: placed));
            Assert.Equal(NodeArtifactOutcome.QuotaExceeded, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 3, 1, placed: placed));
            Assert.Equal(NodeArtifactOutcome.NotFound, await SetTestPartAsync(npgsqlConnection, uploadId, 2, 1, 1, placed: placed));
            Assert.Equal(NodeArtifactOutcome.NotFound, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 1, 1, Guid.NewGuid(), placed: placed));
            Assert.Equal(NodeArtifactOutcome.TooLarge, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 3, DiGi.Node.Constants.Limit.ArtifactStoredBytes, placed: placed));

            Assert.Equal([2, 1, 2], placed);
            NodeArtifactUpload nodeArtifactUpload = (await npgsqlConnection.NodeArtifactUploadAsync(uploadId, 1, null))!;
            Assert.Equal([(1, 1000L), (2, 9000L)], nodeArtifactUpload.Parts.Select(x => (x.Number, x.StoredBytes)));
        }

        /// <summary>
        /// Verifies what counts to the storage of an account: files, unfinished uploads and the storage of running workflows, but not an expired file, and the reservation not a second time for a job of a workflow.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactUpload_Quota()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await InsertTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"));
            (Guid uploadId_File, string sha256) = await StartTestUploadAsync(npgsqlConnection, 1, 'a');
            await SetTestPartAsync(npgsqlConnection, uploadId_File, 1, 1, 5000);
            Assert.Equal(NodeArtifactOutcome.Done, (await CommitTestUploadAsync(npgsqlConnection, uploadId_File, 1, sha256, 5000)).Outcome);

            NodeArtifactUsage nodeArtifactUsage = (await npgsqlConnection.NodeArtifactUsageAsync(1))!;
            Assert.Equal((5000L, 0L, 1024L, 0), (nodeArtifactUsage.ReferenceBytes, nodeArtifactUsage.UploadBytes, nodeArtifactUsage.ReservedBytes, nodeArtifactUsage.UploadCount));

            (Guid uploadId, _) = await StartTestUploadAsync(npgsqlConnection, 1, 'b');
            Assert.Equal(NodeArtifactOutcome.QuotaExceeded, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 1, 4000));
            Assert.Equal(NodeArtifactOutcome.Done, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 1, 4000, isReserved: true));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactReference} SET expires_at = now() - interval '1 second';");
            Assert.Equal(NodeArtifactOutcome.Done, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 2, 4900));
            Assert.Null(await npgsqlConnection.NodeArtifactFileAsync(sha256, 1));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactReference} SET pinned = true;");
            Assert.NotNull(await npgsqlConnection.NodeArtifactFileAsync(sha256, 1));
            Assert.Equal(5000, (await npgsqlConnection.NodeArtifactUsageAsync(1))!.ReferenceBytes);
        }

        /// <summary>
        /// Verifies that an account cannot start uploads without end, and that another account is not affected.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactUpload_Limit()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            for (int i = 0; i < DiGi.Node.Constants.Limit.ArtifactUploads; i++)
            {
                await StartTestUploadAsync(npgsqlConnection, 1, 'a');
            }

            Assert.Equal(NodeArtifactOutcome.LimitReached, await npgsqlConnection.InsertNodeArtifactUploadAsync(new NodeArtifactUpload(Guid.NewGuid(), 1, null, null, null, null, null, NodeArtifactKind.File, new string('a', 64), [], false), testQuotaBytes));
            await StartTestUploadAsync(npgsqlConnection, 2, 'a');
        }

        /// <summary>
        /// Verifies the commit: one file for all accounts, a second commit gets the first answer, a wrong content changes nothing, a file that is gone is placed again, and a failed placement leaves no row.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactUpload_Commit()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            (Guid uploadId, string sha256) = await StartTestUploadAsync(npgsqlConnection, 1, 'a');
            await SetTestPartAsync(npgsqlConnection, uploadId, 1, 1, 100);

            Assert.Equal(NodeArtifactOutcome.Conflict, (await CommitTestUploadAsync(npgsqlConnection, uploadId, 1, new string('b', 64), 100)).Outcome);
            Assert.Equal(NodeArtifactOutcome.NotFound, (await CommitTestUploadAsync(npgsqlConnection, uploadId, 2, sha256, 100)).Outcome);
            await Assert.ThrowsAsync<System.IO.IOException>(() => CommitTestUploadAsync(npgsqlConnection, uploadId, 1, sha256, 100, _ => throw new System.IO.IOException()));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Artifact));

            int placed = 0;
            NodeArtifactCommitResult nodeArtifactCommitResult = await CommitTestUploadAsync(npgsqlConnection, uploadId, 1, sha256, 100, Place);
            Assert.Equal((NodeArtifactOutcome.Done, sha256), (nodeArtifactCommitResult.Outcome, nodeArtifactCommitResult.NodeArtifact?.Sha256));
            Assert.Equal(sha256, (await CommitTestUploadAsync(npgsqlConnection, uploadId, 1, sha256, 100, Place)).NodeArtifact?.Sha256);
            Assert.Equal(NodeArtifactOutcome.Conflict, await SetTestPartAsync(npgsqlConnection, uploadId, 1, 1, 100));
            Assert.Equal(1, placed);

            (Guid uploadId_Other, _) = await StartTestUploadAsync(npgsqlConnection, 2, 'a');
            await CommitTestUploadAsync(npgsqlConnection, uploadId_Other, 2, sha256, 100, Place, storedSha256: "other");
            Assert.Equal((1, "stored"), (placed, (await npgsqlConnection.NodeArtifactFileAsync(sha256, 2))?.StoredSha256));
            Assert.Null(await npgsqlConnection.NodeArtifactFileAsync(sha256, 3));
            Assert.Equal(100, await npgsqlConnection.NodeArtifactBytesAsync());

            (Guid uploadId_Again, _) = await StartTestUploadAsync(npgsqlConnection, 2, 'a');
            await CommitTestUploadAsync(npgsqlConnection, uploadId_Again, 2, sha256, 100, _ => true, storedSha256: "again");
            Assert.Equal("again", (await npgsqlConnection.NodeArtifactFileAsync(sha256, 1))?.StoredSha256);

            bool Place(bool hasRow)
            {
                placed += hasRow ? 0 : 1;
                return !hasRow;
            }
        }

        /// <summary>
        /// Verifies that a later upload of the same file never shortens the time it is kept, and that the pin belongs to its account.
        /// </summary>
        [MediumSkippableFact]
        public async Task Artifact_ExpiryAndPin()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            string sha256 = new('a', 64);
            foreach (int days in new[] { 90, 10 })
            {
                (Guid uploadId, _) = await StartTestUploadAsync(npgsqlConnection, 1, 'a');
                await CommitTestUploadAsync(npgsqlConnection, uploadId, 1, sha256, 100, expiresAt: DateTimeOffset.UtcNow.AddDays(days));
            }

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "expires_at > now() + interval '89 days'"));

            Assert.False(await npgsqlConnection.PinNodeArtifactAsync(sha256, 2, true));
            Assert.True(await npgsqlConnection.PinNodeArtifactAsync(sha256, 1, true));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "pinned"));
            Assert.True(await npgsqlConnection.PinNodeArtifactAsync(sha256, 1, false));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "pinned"));
        }

        /// <summary>
        /// Verifies the job a token stands for: only its own job, only while the claim lives, and the outputs of a claim together stay below what the package says.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactUpload_Job()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            int userId = nodeUser.UserId;
            (Guid _, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET job_token_hash = 'hash' WHERE id = '{jobId}';");

            NodeArtifactJob nodeArtifactJob = (await npgsqlConnection.NodeArtifactJobAsync(jobId, "hash", false))!;
            Assert.Equal((userId, claimId), (nodeArtifactJob.UserId, nodeArtifactJob.ClaimId));
            Assert.NotNull(nodeArtifactJob.PackageManifest?.Name);
            Assert.Null(await npgsqlConnection.NodeArtifactJobAsync(Guid.NewGuid(), "hash", true));
            Assert.Null(await npgsqlConnection.NodeArtifactJobAsync(jobId, "other", true));

            (Guid uploadId_1, string sha256) = await StartTestUploadAsync(npgsqlConnection, userId, 'a', jobId, claimId);
            (Guid uploadId_2, _) = await StartTestUploadAsync(npgsqlConnection, userId, 'b', jobId, claimId);
            Assert.Equal(NodeArtifactOutcome.Done, await SetTestPartAsync(npgsqlConnection, uploadId_1, userId, 1, 600, claimId, 1000));
            Assert.Equal(NodeArtifactOutcome.OutputLimitExceeded, await SetTestPartAsync(npgsqlConnection, uploadId_2, userId, 1, 401, claimId, 1000));
            await CommitTestUploadAsync(npgsqlConnection, uploadId_1, userId, sha256, 600, claimId: claimId);
            Assert.Equal(NodeArtifactOutcome.OutputLimitExceeded, await SetTestPartAsync(npgsqlConnection, uploadId_2, userId, 1, 401, claimId, 1000));
            Assert.Equal(NodeArtifactOutcome.Done, await SetTestPartAsync(npgsqlConnection, uploadId_2, userId, 1, 400, claimId, 1000));

            // An input of the job, not every file of its account.
            Assert.Null(await npgsqlConnection.NodeJobArtifactFileAsync(sha256, jobId));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET input_artifacts = ARRAY['{sha256}'];");
            Assert.NotNull(await npgsqlConnection.NodeJobArtifactFileAsync(sha256, jobId));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NodeAccess} SET revoked_at = now();");
            Assert.Null(await npgsqlConnection.NodeArtifactJobAsync(jobId, "hash", true));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NodeAccess} SET revoked_at = NULL; UPDATE {TableName.Job} SET claimed_at = now() - interval '2 days';");
            Assert.Null(await npgsqlConnection.NodeArtifactJobAsync(jobId, "hash", true));
        }

        /// <summary>
        /// Verifies which uploads the sweep deletes: those left for a day and those of a job that ended, but not the committed outputs of a job that still runs.
        /// </summary>
        [MediumSkippableFact]
        public async Task ArtifactUpload_Expired()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            int userId = nodeUser.UserId;
            (Guid _, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            (Guid uploadId_Fresh, _) = await StartTestUploadAsync(npgsqlConnection, userId, 'a');
            (Guid uploadId_Old, _) = await StartTestUploadAsync(npgsqlConnection, userId, 'b');
            (Guid uploadId_Job, _) = await StartTestUploadAsync(npgsqlConnection, userId, 'c', jobId, claimId);
            (Guid uploadId_Output, string sha256) = await StartTestUploadAsync(npgsqlConnection, userId, 'd', jobId, claimId);
            await CommitTestUploadAsync(npgsqlConnection, uploadId_Output, userId, sha256, 1, claimId: claimId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactUpload} SET updated_at = now() - interval '25 hours' WHERE id IN ('{uploadId_Old}', '{uploadId_Output}');");

            Assert.Equal(1, await npgsqlConnection.DeleteExpiredNodeArtifactUploadsAsync());
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactUpload, $"id = '{uploadId_Output}'"));

            // The folder of a committed upload is not needed any more.
            Assert.Equal(new HashSet<Guid> { uploadId_Fresh, uploadId_Job }, (await npgsqlConnection.ExistingNodeArtifactUploadIdsAsync([uploadId_Fresh, uploadId_Old, uploadId_Job, uploadId_Output]))!.ToHashSet());

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = {(int)NodeJobStatus.Failed};");
            Assert.Equal(2, await npgsqlConnection.DeleteExpiredNodeArtifactUploadsAsync());
            Assert.Equal([uploadId_Fresh], await npgsqlConnection.ExistingNodeArtifactUploadIdsAsync([uploadId_Fresh, uploadId_Job, uploadId_Output]));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Artifact));
        }
    }
}
