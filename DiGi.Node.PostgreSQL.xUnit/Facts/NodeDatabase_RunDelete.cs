using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        // Gives a job the end and the files that a finished run records.
        private static async Task EndTestNodeJobAsync(NpgsqlConnection npgsqlConnection, Guid jobId, NodeJobStatus nodeJobStatus, string[]? sha256s_Input, string[]? sha256s_Output, Guid? workflowId = null)
        {
            string Array(string[]? sha256s) => sha256s is null ? "NULL" : $"'{{{string.Join(",", sha256s)}}}'";

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = {(int)nodeJobStatus}, finished_at = now(), input_artifacts = {Array(sha256s_Input)}, output_artifacts = {Array(sha256s_Output)}, workflow_id = {(workflowId is null ? "NULL" : $"'{workflowId}'")} WHERE id = '{jobId}';");
        }

        private static async Task<string> InsertHeldArtifactAsync(NpgsqlConnection npgsqlConnection, int userId, string text, NodeArtifactRole nodeArtifactRole, Guid? workflowId = null, bool pinned = false)
        {
            string sha256 = await InsertWorkflowArtifactAsync(npgsqlConnection, userId, text, "A.Model");
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ArtifactReference} SET role = {(int)nodeArtifactRole}, pinned = {pinned}, workflow_id = {(workflowId is null ? "NULL" : $"'{workflowId}'")} WHERE owner_user_id = {userId} AND sha256 = '{sha256}';");

            return sha256;
        }

        private static async Task<string> HeldAsync(NpgsqlConnection npgsqlConnection, int userId, string sha256)
        {
            return (await CountAsync(npgsqlConnection, TableName.ArtifactReference, $"owner_user_id = {userId} AND sha256 = '{sha256}'"))!;
        }

        /// <summary>
        /// Verifies that only the owner deletes a job, only when it has ended and is on its own, and that with it go its log, claim, notices and files, kept ones too, but not a file another run has or takes, nor an upload (05 §5, D95).
        /// </summary>
        [MediumSkippableFact]
        public async Task RunDelete_Job()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            int userId = nodeUser.UserId;

            (Guid nodeId, Guid jobId, _) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            Guid packageId = Guid.Parse((await ScalarAsync(npgsqlConnection, $"SELECT package_id FROM {TableName.Job} WHERE id = '{jobId}'"))!);
            Guid jobId_Same = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId_Next = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            string sha256_Own = await InsertHeldArtifactAsync(npgsqlConnection, userId, "own", NodeArtifactRole.Output);
            string sha256_Kept = await InsertHeldArtifactAsync(npgsqlConnection, userId, "kept", NodeArtifactRole.Output, pinned: true);
            string sha256_Same = await InsertHeldArtifactAsync(npgsqlConnection, userId, "same result", NodeArtifactRole.Output);
            string sha256_Taken = await InsertHeldArtifactAsync(npgsqlConnection, userId, "taken by the next", NodeArtifactRole.Output);
            string sha256_Upload = await InsertHeldArtifactAsync(npgsqlConnection, userId, "upload", NodeArtifactRole.Input);
            await InsertHeldArtifactAsync(npgsqlConnection, nodeUser_Other.UserId, "own", NodeArtifactRole.Output);

            await EndTestNodeJobAsync(npgsqlConnection, jobId, NodeJobStatus.Succeeded, [sha256_Upload], [sha256_Own, sha256_Kept, sha256_Same, sha256_Taken]);
            await EndTestNodeJobAsync(npgsqlConnection, jobId_Same, NodeJobStatus.Succeeded, null, [sha256_Same]);
            await EndTestNodeJobAsync(npgsqlConnection, jobId_Next, NodeJobStatus.Failed, [sha256_Taken], null);

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("mine", "script"), userId, 50));
            await ExecuteAsync(npgsqlConnection,
                $"UPDATE {TableName.RunSetup} SET last_job_id = '{jobId}' WHERE user_id = {userId}; " +
                $"INSERT INTO {TableName.JobLog} (job_id, seq, at, level, message) VALUES ('{jobId}', 1, now(), 2, 'line'); " +
                $"INSERT INTO {TableName.Event} (id, recipient_user_id, recipient_email, type, severity, actor, job_id) VALUES ('{Guid.NewGuid()}', {userId}, '{nodeUser.Email}', {(int)NodeEventType.JobSucceeded}, 2, 1, '{jobId}'), ('{Guid.NewGuid()}', {nodeUser_Other.UserId}, '{nodeUser_Other.Email}', {(int)NodeEventType.JobSucceeded}, 2, 1, '{jobId}');");

            // Not another account's, not one that still runs, not one of a workflow.
            Assert.Equal(NodeTransitionOutcome.NotFound, await npgsqlConnection.DeleteNodeJobAsync(jobId, nodeUser_Other.UserId));
            Assert.Equal(NodeTransitionOutcome.NotFound, await npgsqlConnection.DeleteNodeJobAsync(Guid.NewGuid(), userId));
            foreach (NodeJobStatus nodeJobStatus in new[] { NodeJobStatus.Queued, NodeJobStatus.Running, NodeJobStatus.CancelRequested, NodeJobStatus.Interrupted, NodeJobStatus.AwaitingApproval })
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = {(int)nodeJobStatus} WHERE id = '{jobId}';");
                Assert.Equal(NodeTransitionOutcome.Conflict, await npgsqlConnection.DeleteNodeJobAsync(jobId, userId));
            }

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 10, workflow_id = '{Guid.NewGuid()}' WHERE id = '{jobId}';");
            Assert.Equal(NodeTransitionOutcome.Invalid, await npgsqlConnection.DeleteNodeJobAsync(jobId, userId));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET workflow_id = NULL WHERE id = '{jobId}';");
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Own));

            Assert.Equal(NodeTransitionOutcome.Done, await npgsqlConnection.DeleteNodeJobAsync(jobId, userId));
            Assert.Equal(NodeTransitionOutcome.NotFound, await npgsqlConnection.DeleteNodeJobAsync(jobId, userId));

            foreach (string tableName in new[] { TableName.JobLog, TableName.JobClaim })
            {
                Assert.Equal("0", await CountAsync(npgsqlConnection, tableName, $"job_id = '{jobId}'"));
            }

            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId}'"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event, $"job_id = '{jobId}' AND recipient_user_id = {userId}"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"job_id = '{jobId}' AND recipient_user_id = {nodeUser_Other.UserId}"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.RunSetup, $"user_id = {userId} AND last_job_id IS NULL"));

            Assert.Equal("0", await HeldAsync(npgsqlConnection, userId, sha256_Own));
            Assert.Equal("0", await HeldAsync(npgsqlConnection, userId, sha256_Kept));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Same));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Taken));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Upload));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, nodeUser_Other.UserId, sha256_Own));

            // A file goes with its last run, also one a run only took from a run that is gone.
            Assert.Equal(NodeTransitionOutcome.Done, await npgsqlConnection.DeleteNodeJobAsync(jobId_Next, userId));
            Assert.Equal("0", await HeldAsync(npgsqlConnection, userId, sha256_Taken));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Same));
            Assert.Equal(NodeTransitionOutcome.Done, await npgsqlConnection.DeleteNodeJobAsync(jobId_Same, userId));
            Assert.Equal("0", await HeldAsync(npgsqlConnection, userId, sha256_Same));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Upload));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node, $"id = '{nodeId}'"));
        }

        /// <summary>
        /// Verifies that a workflow goes as a whole once it and all its jobs have ended, that a file another workflow uses or a running job is just uploading stays, and that the notice of a disputed machine stays without its link.
        /// </summary>
        [MediumSkippableFact]
        public async Task RunDelete_Workflow()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            int userId = nodeUser.UserId;
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);

            Guid workflowId = await InsertTestWorkflowAsync(npgsqlConnection, nodeUser);
            Guid workflowId_Other = await InsertTestWorkflowAsync(npgsqlConnection, nodeUser);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId_Stopping = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            Guid jobId_Other = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            string sha256_Element = await InsertHeldArtifactAsync(npgsqlConnection, userId, "element", NodeArtifactRole.Intermediate, workflowId);
            string sha256_Shared = await InsertHeldArtifactAsync(npgsqlConnection, userId, "shared element", NodeArtifactRole.Intermediate, workflowId);
            string sha256_Result = await InsertHeldArtifactAsync(npgsqlConnection, userId, "result", NodeArtifactRole.Output, workflowId);
            string sha256_Step = await InsertHeldArtifactAsync(npgsqlConnection, userId, "server step", NodeArtifactRole.Output);
            string sha256_Uploading = await InsertHeldArtifactAsync(npgsqlConnection, userId, "uploading", NodeArtifactRole.Output);
            string sha256_Input = await InsertHeldArtifactAsync(npgsqlConnection, userId, "parameter file", NodeArtifactRole.Input);

            await EndTestNodeJobAsync(npgsqlConnection, jobId, NodeJobStatus.Succeeded, [sha256_Element, sha256_Shared, sha256_Input], [sha256_Result, sha256_Uploading], workflowId);
            await EndTestNodeJobAsync(npgsqlConnection, jobId_Stopping, NodeJobStatus.CancelRequested, [sha256_Element], null, workflowId);
            await EndTestNodeJobAsync(npgsqlConnection, jobId_Other, NodeJobStatus.Running, [sha256_Shared], null, workflowId_Other);
            await ExecuteAsync(npgsqlConnection,
                $"INSERT INTO {TableName.WorkflowStep} (workflow_id, step_id, status, outputs) VALUES ('{workflowId}', 'store', 10, '{{\"result\":[\"{sha256_Step}\"]}}'); " +
                $"UPDATE {TableName.Workflow} SET input_artifacts = '{{{sha256_Input}}}' WHERE id = '{workflowId}'; " +
                $"INSERT INTO {TableName.ArtifactUpload} (id, user_id, job_id, kind, sha256, committed_at) VALUES ('{Guid.NewGuid()}', {userId}, '{jobId_Other}', 1, '{sha256_Uploading}', now()); " +
                $"INSERT INTO {TableName.Event} (id, recipient_user_id, recipient_email, type, severity, actor, workflow_id) VALUES ('{Guid.NewGuid()}', {userId}, '{nodeUser.Email}', {(int)NodeEventType.NodeResultsDisputed}, 3, 1, '{workflowId}'), ('{Guid.NewGuid()}', {userId}, '{nodeUser.Email}', {(int)NodeEventType.WorkflowFailed}, 3, 1, '{workflowId}'); " +
                $"INSERT INTO {TableName.Event} (id, recipient_user_id, recipient_email, type, severity, actor, job_id) VALUES ('{Guid.NewGuid()}', {userId}, '{nodeUser.Email}', {(int)NodeEventType.JobSucceeded}, 2, 1, '{jobId}');");

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeRunSetupAsync(TestRunSetup("mine", null, "study"), userId, 50));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.RunSetup} SET last_workflow_id = '{workflowId}' WHERE user_id = {userId};");

            // It runs, then it has ended while a machine still stops one of its jobs.
            Assert.Equal(NodeTransitionOutcome.Conflict, await npgsqlConnection.DeleteNodeWorkflowAsync(workflowId, userId));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Workflow} SET status = {(int)NodeWorkflowStatus.Canceled}, finished_at = now() WHERE id = '{workflowId}';");
            Assert.Equal(NodeTransitionOutcome.Conflict, await npgsqlConnection.DeleteNodeWorkflowAsync(workflowId, userId));
            Assert.Equal(NodeTransitionOutcome.NotFound, await npgsqlConnection.DeleteNodeWorkflowAsync(workflowId, userId + 1000));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = {(int)NodeJobStatus.Canceled} WHERE id = '{jobId_Stopping}';");

            Assert.Equal(NodeTransitionOutcome.Done, await npgsqlConnection.DeleteNodeWorkflowAsync(workflowId, userId));

            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Workflow, $"id = '{workflowId}'"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.WorkflowStep, $"workflow_id = '{workflowId}'"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job, $"id IN ('{jobId}', '{jobId_Stopping}')"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event, $"job_id = '{jobId}' OR workflow_id = '{workflowId}'"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"type = {(int)NodeEventType.NodeResultsDisputed} AND workflow_id IS NULL"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.RunSetup, $"user_id = {userId} AND last_workflow_id IS NULL"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job, $"id = '{jobId_Other}'"));

            Assert.Equal("0", await HeldAsync(npgsqlConnection, userId, sha256_Element));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Shared));
            Assert.Equal("0", await HeldAsync(npgsqlConnection, userId, sha256_Result));
            Assert.Equal("0", await HeldAsync(npgsqlConnection, userId, sha256_Step));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Uploading));
            Assert.Equal("1", await HeldAsync(npgsqlConnection, userId, sha256_Input));
        }
    }
}
