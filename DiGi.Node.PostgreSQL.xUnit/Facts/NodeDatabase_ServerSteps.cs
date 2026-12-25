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
        private const string serverStepKey = "server.result@1.0.0";

        private static readonly PackageManifest packageManifest_ServerStep = new(
            "server.result",
            "1.0.0",
            PackageTrust.System,
            PackageKind.Step,
            1,
            null,
            null,
            null,
            null,
            NodeSandboxMode.Undefined,
            null,
            null,
            null,
            null,
            null,
            null,
            packagePorts_Input: [new PackagePort("results", NodeArtifactKind.Undefined, PackagePortCount.Many, null, null)],
            packagePorts_Output: [new PackagePort("results", NodeArtifactKind.Undefined, PackagePortCount.Many, null, null)]);

        // A source on a machine and a step of the server that takes what it gives.
        private static async Task<Guid> StartServerStepWorkflowAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser)
        {
            string sha256 = await InsertWorkflowArtifactAsync(npgsqlConnection, nodeUser.UserId, "model", "A.Model");
            NodeWorkflow nodeWorkflow = new("server", "1.0.0", null,
            [
                new("variants", "variants", "1.0.0", [new NodeWorkflowInput("model", "$params.model")], null, null, false),
                new("result", "server.result", "1.0.0", [new NodeWorkflowInput("results", "variants.models")], null, null, false),
            ], null);
            NodeWorkflowRun nodeWorkflowRun = new(
                Guid.NewGuid(),
                nodeUser,
                null,
                nodeWorkflow,
                "hash",
                $"{{\"model\":\"{sha256}\"}}",
                NodeJobTarget.OwnNodes,
                null,
                NodeJobCreator.User,
                new Dictionary<string, string>() { ["variants"] = WorkflowHash("variants"), ["result"] = serverStepKey });

            return (await npgsqlConnection.InsertNodeWorkflowAsync(nodeWorkflowRun, 0)).WorkflowId!.Value;
        }

        private static async Task<NodeWorkflowAdvanceResult> AdvanceServerStepAsync(NpgsqlConnection npgsqlConnection, Guid workflowId)
        {
            return await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles(), packageManifests_ServerStep: [packageManifest_ServerStep]);
        }

        /// <summary>
        /// Verifies the way of a step the server itself runs: it is ready after its producer, makes no job, starts again when it was stopped or the server restarted, and what it gives becomes the result of the workflow.
        /// </summary>
        [MediumSkippableFact]
        public async Task ServerStep_StartToEnd()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            Guid workflowId = await StartServerStepWorkflowAsync(npgsqlConnection, nodeUser);

            NodeWorkflowAdvanceResult nodeWorkflowAdvanceResult = await AdvanceServerStepAsync(npgsqlConnection, workflowId);
            Assert.Equal((1, 0), (nodeWorkflowAdvanceResult.JobCount, nodeWorkflowAdvanceResult.ServerSteps.Count));
            Assert.Null(await npgsqlConnection.StartNodeServerStepAsync(workflowId, "result"));

            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "variants", "models", "A.Model", 3);
            nodeWorkflowAdvanceResult = await AdvanceServerStepAsync(npgsqlConnection, workflowId);
            Assert.Equal(serverStepKey, nodeWorkflowAdvanceResult.ServerSteps["result"]);

            NodeServerStepStartResult nodeServerStepStartResult = (await npgsqlConnection.StartNodeServerStepAsync(workflowId, "result"))!;
            string sha256 = WorkflowHash($"{workflowId}variants0");
            Assert.Equal((1, NodeJobReason.Undefined, sha256), (nodeServerStepStartResult.UserId, nodeServerStepStartResult.Reason, Assert.Single(nodeServerStepStartResult.Inputs["results"])));
            Assert.Equal("result=3 variants=10", await WorkflowStepsAsync(npgsqlConnection, workflowId));

            // The server stopped while it ran.
            Assert.Equal(serverStepKey, (await AdvanceServerStepAsync(npgsqlConnection, workflowId)).ServerSteps["result"]);

            // It was stopped by hand, and waits again.
            Assert.Equal(NodeWorkflowStatus.Running, (await npgsqlConnection.CompleteNodeServerStepAsync(workflowId, "result", NodeJobReason.Undefined, null)).Status);
            Assert.Equal("result=1 variants=10", await WorkflowStepsAsync(npgsqlConnection, workflowId));
            Assert.NotNull(await npgsqlConnection.StartNodeServerStepAsync(workflowId, "result"));

            Assert.Equal(NodeWorkflowStatus.Running, (await npgsqlConnection.CompleteNodeServerStepAsync(workflowId, "result", NodeJobReason.Undefined, new Dictionary<string, List<string>>() { ["results"] = [sha256] }, new NodeServerStepReport(2, 1, "SharedDataWriter"))).Status);
            NodeServerStepReport nodeServerStepReport = (await npgsqlConnection.NodeWorkflowDetailsResultAsync(workflowId, nodeUser.UserId))!.Steps!.Single(x => x.StepId == "result").Report!;
            Assert.Equal((2, 1, "SharedDataWriter"), (nodeServerStepReport.StoredCount, nodeServerStepReport.RefusedCount, nodeServerStepReport.KeptPrivateReason));
            Assert.Equal("NULL", await ScalarAsync(npgsqlConnection, $"SELECT COALESCE(expires_at::text, 'NULL') FROM {TableName.ArtifactReference} WHERE sha256 = '{sha256}'"));
            Assert.Equal(NodeWorkflowStatus.Succeeded, (await AdvanceServerStepAsync(npgsqlConnection, workflowId)).Status);

            Assert.Equal($"{(int)NodeArtifactRole.Output},t", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', role, released_at = now() OR expires_at > now() + interval '80 days') FROM {TableName.ArtifactReference} WHERE sha256 = '{sha256}'"));
            NodeWorkflowOutputResult nodeWorkflowOutputResult = Assert.Single((await npgsqlConnection.NodeWorkflowOutputResultsAsync(workflowId, ["result"]))!);
            Assert.Equal(("result", "results", sha256), (nodeWorkflowOutputResult.StepId, nodeWorkflowOutputResult.Name, nodeWorkflowOutputResult.Sha256));
            Assert.Equal((false, true), (nodeWorkflowOutputResult.Pinned, nodeWorkflowOutputResult.ExpiresAt > DateTimeOffset.UtcNow));
            NodeWorkflowStepState nodeWorkflowStepState = (await npgsqlConnection.NodeWorkflowStepStatesAsync(workflowId))!["result"];
            Assert.Equal((1, 1, 0), (nodeWorkflowStepState.SucceededCount, nodeWorkflowStepState.TotalCount, nodeWorkflowStepState.FailedCount));
        }

        /// <summary>
        /// Verifies that a step of the server that fails, or gives an artifact its account does not hold, fails the workflow with its reason; that one whose workflow was cancelled stores nothing; and that a step this server does not have ends the workflow.
        /// </summary>
        [MediumSkippableFact]
        public async Task ServerStep_FailedCanceledAndUnknown()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            string sha256_Foreign = await InsertWorkflowArtifactAsync(npgsqlConnection, 2, "foreign", "A.Model");
            Dictionary<string, List<string>> outputs = new() { ["results"] = [sha256_Foreign] };

            foreach ((NodeJobReason nodeJobReason, Dictionary<string, List<string>>? outputs_Step, NodeJobReason nodeJobReason_Expected) in new[] { (NodeJobReason.Timeout, null, NodeJobReason.Timeout), (NodeJobReason.Undefined, outputs, NodeJobReason.OutputMismatch) })
            {
                Guid workflowId = await RunningAsync();
                Assert.Equal((NodeWorkflowStatus.Failed, nodeJobReason_Expected), Summary(await npgsqlConnection.CompleteNodeServerStepAsync(workflowId, "result", nodeJobReason, outputs_Step)));
                Assert.Equal("result=11 variants=10", await WorkflowStepsAsync(npgsqlConnection, workflowId));
                Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"workflow_id = '{workflowId}' AND type = {(int)NodeEventType.WorkflowFailed}"));
            }

            Guid workflowId_Canceled = await RunningAsync();
            Assert.True(await npgsqlConnection.IsNodeWorkflowActiveAsync(workflowId_Canceled));
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.CancelNodeWorkflowAsync(workflowId_Canceled, 1)).Outcome);
            Assert.False(await npgsqlConnection.IsNodeWorkflowActiveAsync(workflowId_Canceled));
            Assert.Equal(NodeWorkflowStatus.Undefined, (await npgsqlConnection.CompleteNodeServerStepAsync(workflowId_Canceled, "result", NodeJobReason.Timeout, null)).Status);
            Assert.Equal("result=12 variants=10", await WorkflowStepsAsync(npgsqlConnection, workflowId_Canceled));
            Assert.Null(await npgsqlConnection.StartNodeServerStepAsync(workflowId_Canceled, "result"));

            Guid workflowId_Unknown = await StartServerStepWorkflowAsync(npgsqlConnection, nodeUser);
            Assert.Equal((NodeWorkflowStatus.Failed, NodeJobReason.PackageDisabled), Summary(await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId_Unknown, TestWorkflowFiles())));

            async Task<Guid> RunningAsync()
            {
                Guid result = await StartServerStepWorkflowAsync(npgsqlConnection, nodeUser);
                await AdvanceServerStepAsync(npgsqlConnection, result);
                await FinishWorkflowJobsAsync(npgsqlConnection, result, "variants", "models", "A.Model");
                await AdvanceServerStepAsync(npgsqlConnection, result);
                Assert.NotNull(await npgsqlConnection.StartNodeServerStepAsync(result, "result"));
                return result;
            }

            static (NodeWorkflowStatus Status, NodeJobReason Reason) Summary(NodeWorkflowAdvanceResult nodeWorkflowAdvanceResult) => (nodeWorkflowAdvanceResult.Status, nodeWorkflowAdvanceResult.Reason);
        }

        /// <summary>
        /// Verifies that the steps and references of the version before the server steps get their new columns.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_MissingServerStepColumns_AreAdded()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            await StartServerStepWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"));
            foreach ((string tableName, string column) in new[] { (TableName.WorkflowStep, "outputs"), (TableName.ArtifactReference, "released_at") })
            {
                await ExecuteAsync(npgsqlConnection, $"ALTER TABLE {tableName} DROP COLUMN {column};");
                Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));
                Assert.NotEqual("0", await CountAsync(npgsqlConnection, tableName, $"{column} IS NULL"));
            }
        }
    }
}
