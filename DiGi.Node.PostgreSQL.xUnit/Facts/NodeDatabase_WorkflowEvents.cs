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
        // The events of an account, oldest first, each as its type, its severity and its sentence.
        private static async Task<List<string>> WorkflowEventsAsync(NpgsqlConnection npgsqlConnection, int userId, Guid workflowId)
        {
            NodeEventsResult nodeEventsResult = (await npgsqlConnection.NodeUserEventsAsync(userId))!;

            return [.. nodeEventsResult.NodeEvents!.Where(x => x.WorkflowId == workflowId).Reverse().Select(x => $"{x.Type} {x.Severity}: {x.Text}")];
        }

        private static async Task<string> WorkflowEndAsync(NpgsqlConnection npgsqlConnection, Guid workflowId)
        {
            return $"{await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', status, reason) FROM {TableName.Workflow} WHERE id = '{workflowId}'")}";
        }

        /// <summary>
        /// Verifies that a workflow of five jobs tells two things, that it was started and that it finished with one failed element, and that none of its jobs tells anything.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowEvents_StartedAndFinished()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, nodeUser);

            // One job goes the way of a machine: claimed, started, failed.
            NodeJob nodeJob = (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!;
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.StartNodeJobAsync(nodeId, nodeJob.Id, nodeJob.ClaimId!.Value)).Outcome);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 11, reason = {(int)NodeJobReason.Crash}, finished_at = now() WHERE id = '{nodeJob.Id}';");
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "simulate", "result", "A.Result");
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "compare", "table", null);
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());

            Assert.Equal(
                [
                    "WorkflowStarted Info: Workflow 'study 1.0.0' was started by you.",
                    "WorkflowSucceeded Warning: Workflow 'study 1.0.0' finished: 2 of 3 elements succeeded, 1 failed.",
                ],
                await WorkflowEventsAsync(npgsqlConnection, nodeUser.UserId, workflowId));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event, "job_id IS NOT NULL"));
        }

        /// <summary>
        /// Verifies that neither the start, nor the end, nor the cancellation by the operator is stored without its event.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowEvents_SameTransaction()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, nodeUser, null);
            string state = $"SELECT string_agg(concat_ws(',', id, status, reason, finished_at), ';' ORDER BY id) FROM {TableName.Workflow}";
            string? state_Before = await ScalarAsync(npgsqlConnection, state);

            await AssertBoundToEventAsync(npgsqlConnection, () => StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), WorkflowHash("model")));
            await AssertBoundToEventAsync(npgsqlConnection, () => npgsqlConnection.StopNodeWorkflowsAsync(userId: 1));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 11, reason = {(int)NodeJobReason.Crash}, finished_at = now() WHERE step_id = 'simulate' AND element_index = 2;");
            await AssertBoundToEventAsync(npgsqlConnection, () => npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles()));

            Assert.Equal(state_Before, await ScalarAsync(npgsqlConnection, state));
        }

        /// <summary>
        /// Verifies that a failed workflow names the step, what most of its elements failed of and that the finished results are kept, and that one with too many jobs gives the number and the limit.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowEvents_Failed()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 11, reason = {(int)NodeJobReason.Timeout}, finished_at = now() WHERE step_id = 'simulate' AND element_index > 0;");
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            Assert.Equal("WorkflowFailed Warning: Workflow 'study 1.0.0' failed at step 'simulate': 2 of 3 elements failed, most often because it ran out of time. The finished results were kept. Open the workflow to see what failed.", (await WorkflowEventsAsync(npgsqlConnection, 1, workflowId))[1]);

            workflowId = (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"), TestWorkflow(), WorkflowHash("model"))).WorkflowId!.Value;
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "variants", "models", "A.Model", 2001);
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            Assert.Equal("WorkflowFailed Warning: Workflow 'study 1.0.0' failed at step 'simulate': it would have made 2001 jobs, and 2000 are allowed. The finished results were kept. Start it with fewer elements.", (await WorkflowEventsAsync(npgsqlConnection, 1, workflowId))[1]);
        }

        /// <summary>
        /// Verifies the severity by who started the workflow, and that its owner is not told about their own cancellation.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowEvents_ActorAndOwnCancellation()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"));
            await npgsqlConnection.CancelNodeWorkflowAsync(workflowId, 1);
            Assert.Single(await WorkflowEventsAsync(npgsqlConnection, 1, workflowId));

            NodeWorkflow nodeWorkflow = TestWorkflow();
            NodeWorkflowRun nodeWorkflowRun = new(Guid.NewGuid(), new NodeUser(1, "a@b.c"), null, nodeWorkflow, "hash", $"{{\"model\":\"{WorkflowHash("model")}\"}}", NodeJobTarget.OwnNodes, null, NodeJobCreator.AccessToken, nodeWorkflow.Steps!.ToDictionary(x => x.Id!, x => WorkflowHash(x.PackageName!)));

            // A token starts a workflow without the user's answer only when its permissions say so.
            Guid accessTokenId = Guid.NewGuid();
            await npgsqlConnection.SetNodeAiPermissionAsync(new NodeUser(1, "a@b.c"), NodePermissionSubject.AccessToken, accessTokenId, "Desktop", new NodePermissionSettings(NodePermissionMode.AutomaticOwnMachines, null, null, null), true, false);
            NodeAiRun nodeAiRun = new(NodeJobCreator.AccessToken, accessTokenId, "Desktop", null, NodePermissionAction.RunOnOwnMachines, null, null);

            Assert.Equal(NodeInsertOutcome.Inserted, (await npgsqlConnection.InsertNodeWorkflowAsync(nodeWorkflowRun, 0, nodeAiRun)).Outcome);
            Assert.Equal(["WorkflowStarted Notice: Workflow 'study 1.0.0' was started by the access token 'Desktop'. Allowed by: the mode of the AI permissions."], await WorkflowEventsAsync(npgsqlConnection, 1, nodeWorkflowRun.Id));
        }

        /// <summary>
        /// Verifies what a stop of the operator does to workflows (04 §5.1, §5.2): one with a stopped job, one that still needs the stopped script and those of a disconnected account are cancelled as a whole with one event, others go on.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowEvents_StoppedByOperator()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            NodeUser nodeUser_Other = new(2, "d@e.f");
            string stopped = $"12,{(int)NodeJobReason.StoppedByOperator}";
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, nodeUser);
            string sha256 = await InsertWorkflowArtifactAsync(npgsqlConnection, 2, "model", "A.Model");
            Guid workflowId_Other = (await StartTestWorkflowAsync(npgsqlConnection, nodeUser_Other, TestWorkflow(), sha256)).WorkflowId!.Value;
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId_Other, TestWorkflowFiles());

            // Everything is stopped: only a job on a machine is stopped, and what waits stays.
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 3 WHERE workflow_id = '{workflowId}' AND element_index = 1;");
            Assert.Equal(1, (await npgsqlConnection.StopNodeServiceAsync("fact")).JobCount);
            Assert.Equal((stopped, "3,0"), (await WorkflowEndAsync(npgsqlConnection, workflowId), await WorkflowEndAsync(npgsqlConnection, workflowId_Other)));
            Assert.Equal("12 12 12", await WorkflowJobsAsync(npgsqlConnection, workflowId, "simulate"));
            Assert.Equal("WorkflowCanceled Notice: Workflow 'study 1.0.0' was cancelled: the operator stopped it.", (await WorkflowEventsAsync(npgsqlConnection, 1, workflowId))[1]);
            await npgsqlConnection.ResumeNodeServiceAsync("fact", null);

            // The last step needs the script, and no job of it exists yet.
            string packageId = (await ScalarAsync(npgsqlConnection, $"SELECT id FROM {TableName.Package} WHERE name = 'compare'"))!;
            Assert.Equal(0, (await npgsqlConnection.StopNodePackageAsync(Guid.Parse(packageId), "fact")).JobCount);
            Assert.Equal(stopped, await WorkflowEndAsync(npgsqlConnection, workflowId_Other));
            Assert.Equal(2, (await WorkflowEventsAsync(npgsqlConnection, 2, workflowId_Other)).Count);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET disabled_at = NULL;");

            // An account is disconnected, and only its workflow ends.
            workflowId = (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256)).WorkflowId!.Value;
            workflowId_Other = (await StartTestWorkflowAsync(npgsqlConnection, nodeUser_Other, TestWorkflow(), sha256)).WorkflowId!.Value;
            await npgsqlConnection.DisconnectNodeAccountAsync(nodeUser, "fact");
            Assert.Equal((stopped, "3,0"), (await WorkflowEndAsync(npgsqlConnection, workflowId), await WorkflowEndAsync(npgsqlConnection, workflowId_Other)));

            // A stop that ended before it reached the workflow is made good by the next step forward, also while everything is stopped.
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId_Other, TestWorkflowFiles());
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 12, reason = {(int)NodeJobReason.StoppedByOperator} WHERE workflow_id = '{workflowId_Other}'; INSERT INTO {TableName.ServiceStop} (id, stop_reason) VALUES (gen_random_uuid(), 'fact');");
            Assert.Equal(NodeWorkflowStatus.Canceled, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId_Other, TestWorkflowFiles())).Status);
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event, "job_id IS NOT NULL"));
        }

        /// <summary>
        /// Verifies which workflows wait, and that a stuck one is told after ten minutes, once, however often a machine comes and goes, and again only after a machine took one of its jobs.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowEvents_Stuck()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, nodeUser);
            string age = $"UPDATE {TableName.Workflow} SET stuck_since = stuck_since - interval '10 minutes';";

            NodeWaitingWorkflowResult nodeWaitingWorkflowResult = Assert.Single((await npgsqlConnection.NodeWaitingWorkflowResultsAsync())!);
            Assert.Equal((workflowId, 1), (nodeWaitingWorkflowResult.WorkflowId, nodeWaitingWorkflowResult.PackageIds.Count));

            Assert.Equal(0, await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]));
            Assert.Equal(0, await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]));
            await ExecuteAsync(npgsqlConnection, age);
            Assert.Equal(0, await npgsqlConnection.SetNodeStuckWorkflowsAsync([]));
            Assert.Equal(0, await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]));
            await ExecuteAsync(npgsqlConnection, age);
            Assert.Equal(1, await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]));
            Assert.Equal("WorkflowStuck Warning: Workflow 'study 1.0.0' is stuck: for 10 minutes no machine that fits could go on with its jobs.", (await WorkflowEventsAsync(npgsqlConnection, nodeUser.UserId, workflowId))[1]);

            // The machine is there for a moment and takes nothing.
            await npgsqlConnection.SetNodeStuckWorkflowsAsync([]);
            await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]);
            await ExecuteAsync(npgsqlConnection, age);
            Assert.Equal(0, await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]));

            // It takes a job, so the workflow moves; then it is gone again, and an interrupted job waits for nobody else.
            Guid jobId = (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id;
            Assert.Empty((await npgsqlConnection.NodeWaitingWorkflowResultsAsync())!);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 5, interrupted_at = now() WHERE id = '{jobId}'; UPDATE {TableName.Job} SET status = 11 WHERE status = 1;");
            Assert.Empty(Assert.Single((await npgsqlConnection.NodeWaitingWorkflowResultsAsync())!).PackageIds);
            Assert.Equal(0, await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.JobClaim} SET claimed_at = claimed_at - interval '1 second'; {age}");
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.JobClaim} SET claimed_at = now() - interval '11 minutes'; UPDATE {TableName.Event} SET created_at = now() - interval '12 minutes';");
            Assert.Equal(1, await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]));

            await npgsqlConnection.CancelNodeWorkflowAsync(workflowId, nodeUser.UserId);
            Assert.Equal(0, await npgsqlConnection.SetNodeStuckWorkflowsAsync([workflowId]));
        }

        /// <summary>
        /// Verifies that a machine that goes offline with jobs of a workflow tells its owner once, and the owner of the workflow nothing.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowEvents_MachineOffline()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            NodeUser nodeUser_Owner = new(2, "d@e.f");
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser_Owner);
            await MapTestWorkflowAsync(npgsqlConnection, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 5, interrupted_at = now(), claimed_node_id = '{nodeId}' WHERE status = 1; UPDATE {TableName.Node} SET last_seen_at = now() - interval '20 minutes'; DELETE FROM {TableName.Event};");

            Assert.Equal(1, await npgsqlConnection.InsertNodeMachineTimelyEventsAsync());
            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT recipient_user_id FROM {TableName.Event}"));
        }
    }
}
