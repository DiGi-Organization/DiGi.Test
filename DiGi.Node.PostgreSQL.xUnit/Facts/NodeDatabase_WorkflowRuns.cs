using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        private static string WorkflowHash(string text)
        {
            return System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }

        // The three packages of 18 §5.1: a source that gives a collection of models, a simulation of one model, and a comparison of all results.
        private static List<PackageManifest> WorkflowManifests(bool isDeterministic = false)
        {
            PackageManifest manifest(string name, PackagePort[] inputs, PackagePort output) => new(
                name,
                "1.0.0",
                PackageTrust.System,
                PackageKind.Step,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("a.dll", "A.Step"),
                null,
                NodeSandboxMode.Lpac,
                """{"type":"object","properties":{"count":{"type":"integer"}}}""",
                [new PackageFile("lib/a.dll", new string('a', 64), 1)],
                new PackageExecution(true, isDeterministic, 5, false),
                null,
                new PackageResources(1, 0, 1),
                new PackageLimits(720, 256, null, 1),
                null,
                inputs,
                [output]);

            return
            [
                manifest("variants", [new PackagePort("model", NodeArtifactKind.Object, PackagePortCount.One, ["A.Model"], null)], new PackagePort("models", NodeArtifactKind.Object, PackagePortCount.Many, ["A.Model"], null)),
                manifest("simulate", [new PackagePort("model", NodeArtifactKind.Object, PackagePortCount.Many, ["A.Model"], null)], new PackagePort("result", NodeArtifactKind.Object, PackagePortCount.One, ["A.Result"], null)),
                manifest("compare", [new PackagePort("results", NodeArtifactKind.Object, PackagePortCount.Many, ["A.Result"], null)], new PackagePort("table", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])),
            ];
        }

        private static NodeWorkflow TestWorkflow(string over = "variants.models", int batchSize = 1, int? maxFailed = 1, bool allowEmpty = false)
        {
            List<NodeWorkflowStep> nodeWorkflowSteps =
            [
                new("simulate", "simulate", "1.0.0", [new NodeWorkflowInput("model", "$item")], null, new NodeWorkflowMap(over, batchSize), allowEmpty),
                new("compare", "compare", "1.0.0", [new NodeWorkflowInput("results", "simulate.result[*]")], null, null, false),
            ];

            if (over == "variants.models")
            {
                nodeWorkflowSteps.Insert(0, new("variants", "variants", "1.0.0", [new NodeWorkflowInput("model", "$params.model")], """{"count":"$params.count"}""", null, false));
            }

            return new NodeWorkflow("study", "1.0.0", """{"type":"object","properties":{"model":{"type":"string"},"count":{"type":"integer"}}}""", nodeWorkflowSteps, maxFailed is null ? null : [new NodeWorkflowFailurePolicy("simulate", maxFailed, null)]);
        }

        private static async Task InsertWorkflowPackagesAsync(NpgsqlConnection npgsqlConnection, bool isDeterministic = false)
        {
            foreach (PackageManifest packageManifest in WorkflowManifests(isDeterministic))
            {
                Guid packageId = await InsertTestPackageAsync(npgsqlConnection, packageManifest);
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET sha256 = '{WorkflowHash(packageManifest.Name!)}' WHERE id = '{packageId}';");
            }
        }

        // An artifact of an account, as a commit leaves it.
        private static async Task<string> InsertWorkflowArtifactAsync(NpgsqlConnection npgsqlConnection, int userId, string text, string? typeName, int elementCount = 1, Guid? workflowId = null)
        {
            string sha256 = WorkflowHash(text);
            string expiresAt = workflowId is null ? "now() + interval '90 days'" : "NULL";
            string workflowIdText = workflowId is null ? "NULL" : $"'{workflowId}'";
            string columns = typeName is null ? "2, NULL, NULL" : $"1, ARRAY['{typeName}'], {elementCount}";
            await ExecuteAsync(npgsqlConnection,
                $"INSERT INTO {TableName.Artifact} (sha256, kind, type_names, element_count, stored_sha256, stored_bytes, content_bytes) VALUES ('{sha256}', {columns}, 'stored', 100, 100) ON CONFLICT DO NOTHING; " +
                $"INSERT INTO {TableName.ArtifactReference} (owner_user_id, sha256, role, workflow_id, media_type, file_name, expires_at) VALUES ({userId}, '{sha256}', {(workflowId is null ? 1 : 2)}, {workflowIdText}, {(typeName is null ? "'text/csv', 'a.csv'" : "NULL, NULL")}, {expiresAt}) ON CONFLICT DO NOTHING;");

            return sha256;
        }

        private static async Task<NodeWorkflowInsertResult> StartTestWorkflowAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, NodeWorkflow nodeWorkflow, string sha256_Model, Guid? requestId = null, long reservedBytes = 0, int count = 3)
        {
            NodeWorkflowRun nodeWorkflowRun = new(
                Guid.NewGuid(),
                nodeUser,
                requestId,
                nodeWorkflow,
                "hash",
                $"{{\"model\":\"{sha256_Model}\",\"count\":{count}}}",
                NodeJobTarget.OwnNodes,
                null,
                NodeJobCreator.User,
                nodeWorkflow.Steps!.ToDictionary(x => x.Id!, x => WorkflowHash(x.PackageName!)));

            return await npgsqlConnection.InsertNodeWorkflowAsync(nodeWorkflowRun, reservedBytes);
        }

        private static NodeWorkflowFiles TestWorkflowFiles(Func<string, bool>? func_Exists = null)
        {
            return new NodeWorkflowFiles(func_Exists ?? (_ => true), (_, hasRow) => !hasRow);
        }

        private static List<NodeWorkflowElement> TestWorkflowElements(string text, int count)
        {
            return [.. Enumerable.Range(0, count).Select(x => new NodeWorkflowElement(WorkflowHash($"{text}{x}"), "A.Model", "stored", 100, 100, "path"))];
        }

        // Ends the queued jobs of a step as machines would: those at the given places in the order of the elements fail, the others give one output.
        private static async Task FinishWorkflowJobsAsync(NpgsqlConnection npgsqlConnection, Guid workflowId, string stepId, string outputName, string? typeName, int elementCount = 1, params int[] failed)
        {
            string ids = await ScalarAsync(npgsqlConnection, $"SELECT string_agg(id::text, ',' ORDER BY element_index) FROM {TableName.Job} WHERE workflow_id = '{workflowId}' AND step_id = '{stepId}' AND status = 1") ?? string.Empty;
            int userId = int.Parse((await ScalarAsync(npgsqlConnection, $"SELECT owner_user_id FROM {TableName.Workflow} WHERE id = '{workflowId}'"))!, System.Globalization.CultureInfo.InvariantCulture);
            string[] ids_Split = ids.Split(',', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < ids_Split.Length; i++)
            {
                if (failed.Contains(i))
                {
                    await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 11, reason = {(int)NodeJobReason.Crash}, error_message = 'broken', finished_at = now() WHERE id = '{ids_Split[i]}';");
                    continue;
                }

                string sha256 = await InsertWorkflowArtifactAsync(npgsqlConnection, userId, $"{workflowId}{stepId}{i}", typeName, elementCount, workflowId);
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 10, result = '{{}}', outputs = '{{\"{outputName}\":[\"{sha256}\"]}}', output_artifacts = ARRAY['{sha256}'], finished_at = now() WHERE id = '{ids_Split[i]}';");
            }
        }

        private static async Task<string?> WorkflowStepsAsync(NpgsqlConnection npgsqlConnection, Guid workflowId)
        {
            return await ScalarAsync(npgsqlConnection, $"SELECT string_agg(step_id || '=' || status, ' ' ORDER BY step_id) FROM {TableName.WorkflowStep} WHERE workflow_id = '{workflowId}'");
        }

        private static async Task<string?> WorkflowJobsAsync(NpgsqlConnection npgsqlConnection, Guid workflowId, string stepId)
        {
            return await ScalarAsync(npgsqlConnection, $"SELECT string_agg(status::text, ' ' ORDER BY element_index) FROM {TableName.Job} WHERE workflow_id = '{workflowId}' AND step_id = '{stepId}'");
        }

        // The storage a workflow holds back, in MiB.
        private static async Task<string?> WorkflowReservedAsync(NpgsqlConnection npgsqlConnection, Guid workflowId)
        {
            return await ScalarAsync(npgsqlConnection, $"SELECT reserved_bytes / 1048576 FROM {TableName.Workflow} WHERE id = '{workflowId}'");
        }

        // The workflow of 18 §5.1 up to its three simulations.
        private static async Task<Guid> MapTestWorkflowAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, int? maxFailed = 1)
        {
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            string sha256_Model = await InsertWorkflowArtifactAsync(npgsqlConnection, nodeUser.UserId, "model", "A.Model");
            Guid workflowId = (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(maxFailed: maxFailed), sha256_Model)).WorkflowId!.Value;

            NodeWorkflowFiles nodeWorkflowFiles = TestWorkflowFiles();
            Assert.Equal(1, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles)).JobCount);
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "variants", "models", "A.Model", 3);
            NodeWorkflowAdvanceResult nodeWorkflowAdvanceResult = await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles);
            Assert.Equal((0, true), (nodeWorkflowAdvanceResult.JobCount, nodeWorkflowAdvanceResult.CollectionSha256 is not null));
            nodeWorkflowFiles.Elements[nodeWorkflowAdvanceResult.CollectionSha256!] = TestWorkflowElements("element", 3);
            Assert.Equal(3, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles)).JobCount);

            return workflowId;
        }

        /// <summary>
        /// Verifies the whole way of a workflow: a source, one job for each element of its collection, a comparison that is told how many elements are missing, the result with its dates and the storage held back meanwhile. Asking again changes nothing.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_MapAndReduce()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, nodeUser);

            Assert.Equal("1 1 1", await WorkflowJobsAsync(npgsqlConnection, workflowId, "simulate"));
            Assert.Equal("4", await WorkflowReservedAsync(npgsqlConnection, workflowId));
            Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.Artifact, "type_names = ARRAY['A.Model'] AND element_count = 1 AND stored_sha256 = 'stored' AND sha256 <> '" + WorkflowHash("model") + "'"));
            Assert.Equal(WorkflowHash("element1"), await ScalarAsync(npgsqlConnection, $"SELECT input_artifacts[1] FROM {TableName.Job} WHERE step_id = 'simulate' AND element_index = 1"));
            Assert.Equal(0, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles())).JobCount);
            Assert.Equal("{\"count\": 3}", await ScalarAsync(npgsqlConnection, $"SELECT ((input ->> 'ParametersJson')::jsonb)::text FROM {TableName.Job} WHERE step_id = 'variants'"));

            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "simulate", "result", "A.Result", 1, 1);
            NodeWorkflowAdvanceResult nodeWorkflowAdvanceResult = await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            Assert.Equal((NodeWorkflowStatus.Running, 1), (nodeWorkflowAdvanceResult.Status, nodeWorkflowAdvanceResult.JobCount));
            NodeStepRequest nodeStepRequest = new(System.Text.Json.Nodes.JsonNode.Parse((await ScalarAsync(npgsqlConnection, $"SELECT input::text FROM {TableName.Job} WHERE step_id = 'compare'"))!) as System.Text.Json.Nodes.JsonObject);
            NodeStepRequestInput nodeStepRequestInput = Assert.Single(nodeStepRequest.Inputs!);
            Assert.Equal(("results", 3, 2), (nodeStepRequestInput.Name, nodeStepRequestInput.ExpectedCount, nodeStepRequestInput.ActualCount));
            Assert.Equal([WorkflowHash($"{workflowId}simulate0"), WorkflowHash($"{workflowId}simulate2")], nodeStepRequestInput.Sha256s);

            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "compare", "table", null);
            Assert.Equal(NodeWorkflowStatus.Succeeded, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles())).Status);
            Assert.Equal("0", await WorkflowReservedAsync(npgsqlConnection, workflowId));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, $"role = 3 AND sha256 = '{WorkflowHash($"{workflowId}compare0")}' AND expires_at > now() + interval '89 days'"));
            Assert.Equal("6", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "role = 2 AND expires_at BETWEEN now() + interval '6 days' AND now() + interval '8 days'"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "expires_at IS NULL"));

            NodeWorkflowDetailsResult nodeWorkflowDetailsResult = (await npgsqlConnection.NodeWorkflowDetailsResultAsync(workflowId, 1))!;
            Assert.Equal((NodeWorkflowStatus.Succeeded, 3, 3, 1), (nodeWorkflowDetailsResult.NodeWorkflow!.Status, nodeWorkflowDetailsResult.NodeWorkflow.StepCount, nodeWorkflowDetailsResult.NodeWorkflow.EndedStepCount, nodeWorkflowDetailsResult.NodeWorkflow.FailedCount));
            NodeWorkflowStepResult nodeWorkflowStepResult = nodeWorkflowDetailsResult.Steps![1];
            Assert.Equal(("simulate", 3, 2, 1), (nodeWorkflowStepResult.StepId, nodeWorkflowStepResult.TotalCount, nodeWorkflowStepResult.SucceededCount, nodeWorkflowStepResult.FailedCount));
            NodeWorkflowFailureResult nodeWorkflowFailureResult = Assert.Single(nodeWorkflowStepResult.Failures!);
            Assert.Equal((1, NodeJobReason.Crash, "broken"), (nodeWorkflowFailureResult.ElementIndex, nodeWorkflowFailureResult.Reason, nodeWorkflowFailureResult.Message));
            NodeWorkflowOutputResult nodeWorkflowOutputResult = Assert.Single(nodeWorkflowDetailsResult.Outputs!);
            Assert.Equal(("compare", "table", "a.csv"), (nodeWorkflowOutputResult.StepId, nodeWorkflowOutputResult.Name, nodeWorkflowOutputResult.FileName));
            Assert.Null(await npgsqlConnection.NodeWorkflowDetailsResultAsync(workflowId, 2));
            Assert.Empty((await npgsqlConnection.NodeWorkflowResultsAsync(2, 10))!);
            Assert.Empty((await npgsqlConnection.NodeWorkflowResultsAsync(1, 10, NodeWorkflowStatus.Running))!);
        }

        /// <summary>
        /// Verifies that one failure more than the policy allows ends the workflow at once, cancels what waits, makes nothing new and keeps the finished elements as its result.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_FailureLimit()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"), null);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 11, reason = {(int)NodeJobReason.Crash}, finished_at = now() WHERE step_id = 'simulate' AND element_index = 2;");

            NodeWorkflowAdvanceResult nodeWorkflowAdvanceResult = await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());

            Assert.Equal((NodeWorkflowStatus.Failed, NodeJobReason.StepFailed), (nodeWorkflowAdvanceResult.Status, nodeWorkflowAdvanceResult.Reason));
            Assert.Equal("12 12 11", await WorkflowJobsAsync(npgsqlConnection, workflowId, "simulate"));
            Assert.Equal("compare=12 simulate=11 variants=10", await WorkflowStepsAsync(npgsqlConnection, workflowId));
            Assert.Equal(["variants"], (await npgsqlConnection.NodeWorkflowDetailsResultAsync(workflowId, 1))!.Outputs!.Select(x => x.StepId));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, $"role = 3 AND sha256 = '{WorkflowHash($"{workflowId}variants0")}'"));

            // The list is limited, so the failure must not stand behind the jobs that were canceled because of it.
            string columns = (await ScalarAsync(npgsqlConnection, $"SELECT string_agg(quote_ident(column_name), ', ' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema || '.' || table_name = '{TableName.Job}' AND is_generated = 'NEVER' AND column_name NOT IN ('id', 'request_id')"))!;
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Job} (id, {columns}) SELECT gen_random_uuid(), {columns} FROM {TableName.Job}, generate_series(1, 201) WHERE step_id = 'simulate' AND element_index = 0;");
            List<NodeWorkflowFailureResult> nodeWorkflowFailureResults = (await npgsqlConnection.NodeWorkflowDetailsResultAsync(workflowId, 1))!.Steps![1].Failures!;
            Assert.Equal((200, 2, NodeJobReason.Crash), (nodeWorkflowFailureResults.Count, nodeWorkflowFailureResults[0].ElementIndex, nodeWorkflowFailureResults[0].Reason));
        }

        /// <summary>
        /// Verifies the cancellation: a waiting job ends, a running one is asked to stop and its machine is named, nothing new is made, a second one is the first, and another account finds no workflow.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_Cancel()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, nodeUser);
            Assert.Equal(NodeClaimOutcome.Claimed, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).Outcome);

            Assert.Equal(NodeTransitionOutcome.NotFound, (await npgsqlConnection.CancelNodeWorkflowAsync(workflowId, nodeUser.UserId + 1)).Outcome);
            (NodeTransitionOutcome nodeTransitionOutcome, NodeWorkflowAdvanceResult? nodeWorkflowAdvanceResult) = await npgsqlConnection.CancelNodeWorkflowAsync(workflowId, nodeUser.UserId);

            Assert.Equal(NodeTransitionOutcome.Done, nodeTransitionOutcome);
            Assert.Equal([nodeId], nodeWorkflowAdvanceResult!.NodeIds);
            Assert.Equal(("1", "2"), (await CountAsync(npgsqlConnection, TableName.Job, "status = 4"), await CountAsync(npgsqlConnection, TableName.Job, $"status = 12 AND reason = {(int)NodeJobReason.User}")));
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.CancelNodeWorkflowAsync(workflowId, nodeUser.UserId)).Outcome);
            Assert.Equal(NodeWorkflowStatus.Canceled, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles())).Status);
            Assert.Equal("4", await CountAsync(npgsqlConnection, TableName.Job));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Workflow} SET status = 10;");
            Assert.Equal(NodeTransitionOutcome.Conflict, (await npgsqlConnection.CancelNodeWorkflowAsync(workflowId, nodeUser.UserId)).Outcome);
        }

        /// <summary>
        /// Verifies what a start is refused for: a used request id, too many running workflows, a full account, an artifact of another account and a stopped service, which also holds up the workflows that run.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_StartRefusals()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            string sha256_Model = await InsertWorkflowArtifactAsync(npgsqlConnection, 1, "model", "A.Model");
            Guid requestId = Guid.NewGuid();
            const long gigabyteBytes = DiGi.Node.Constants.Limit.GigabyteBytes;

            Assert.Equal(NodeInsertOutcome.NotFound, (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(2, "d@e.f"), TestWorkflow(), sha256_Model)).Outcome);
            Assert.Equal(NodeInsertOutcome.QuotaExceeded, (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model, reservedBytes: 20 * gigabyteBytes)).Outcome);

            NodeWorkflowInsertResult nodeWorkflowInsertResult = await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model, requestId, 12 * gigabyteBytes);
            Assert.Equal(NodeInsertOutcome.Inserted, nodeWorkflowInsertResult.Outcome);
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "expires_at IS NULL"));
            Assert.Equal(NodeInsertOutcome.QuotaExceeded, (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model, reservedBytes: 9 * gigabyteBytes)).Outcome);

            NodeWorkflowInsertResult nodeWorkflowInsertResult_Repeated = await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model, requestId);
            Assert.Equal((NodeInsertOutcome.Repeated, nodeWorkflowInsertResult.WorkflowId), (nodeWorkflowInsertResult_Repeated.Outcome, nodeWorkflowInsertResult_Repeated.WorkflowId));
            Assert.Equal(NodeInsertOutcome.Conflict, (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model, requestId, count: 4)).Outcome);

            for (int i = 0; i < 4; i++)
            {
                Assert.Equal(NodeInsertOutcome.Inserted, (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model)).Outcome);
            }

            Assert.Equal(NodeInsertOutcome.LimitReached, (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model)).Outcome);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Workflow} SET status = 10 WHERE id <> '{nodeWorkflowInsertResult.WorkflowId}'; INSERT INTO {TableName.ServiceStop} (id, stop_reason) VALUES (gen_random_uuid(), 'fact');");
            Assert.Equal(NodeInsertOutcome.Unavailable, (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model)).Outcome);
            Assert.Equal(NodeWorkflowStatus.Undefined, (await npgsqlConnection.AdvanceNodeWorkflowAsync(nodeWorkflowInsertResult.WorkflowId!.Value, TestWorkflowFiles())).Status);
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job));
        }

        /// <summary>
        /// Verifies the boundaries of D87: a workflow of 50 jobs runs in an account that may have 20 and counts there as one, tells two things and nothing per job, and a changed number of running workflows counts for the next start.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_CountsAsOneJob()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = new(1, "a@b.c");
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            string sha256_Model = await InsertWorkflowArtifactAsync(npgsqlConnection, 1, "model", "A.Model");
            Guid workflowId = (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(maxFailed: 1), sha256_Model)).WorkflowId!.Value;
            NodeWorkflowFiles nodeWorkflowFiles = TestWorkflowFiles();
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles);
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "variants", "models", "A.Model", 50);
            string sha256_Collection = (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles)).CollectionSha256!;
            nodeWorkflowFiles.Elements[sha256_Collection] = TestWorkflowElements("element", 50);
            Assert.Equal(50, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles)).JobCount);

            Assert.Equal(1, (await npgsqlConnection.NodeSettingUsagesAsync(1))!.First(x => x.Key == "jobs.maxActive").Value);
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            for (int i = 0; i < 19; i++)
            {
                await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            }

            Assert.Equal(NodeInsertOutcome.LimitReached, (await npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId), NodeJobCreator.User, null, null)).Outcome);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 10, finished_at = now() WHERE workflow_id IS NULL;");
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("workflows.maxRunning", NodeSettingSource.Platform, null, 1, "fact")).Outcome);
            Assert.Equal(NodeInsertOutcome.LimitReached, (await StartTestWorkflowAsync(npgsqlConnection, nodeUser, TestWorkflow(), sha256_Model)).Outcome);

            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "simulate", "result", "A.Result");
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles);
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "compare", "table", null);
            Assert.Equal(NodeWorkflowStatus.Succeeded, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles)).Status);
            Assert.Equal($"{(int)NodeEventType.WorkflowStarted} {(int)NodeEventType.WorkflowSucceeded}", await ScalarAsync(npgsqlConnection, $"SELECT string_agg(type::text, ' ' ORDER BY type) FROM {TableName.Event} WHERE workflow_id = '{workflowId}' OR job_id IN (SELECT id FROM {TableName.Job} WHERE workflow_id = '{workflowId}')"));
        }

        /// <summary>
        /// Verifies the reasons a step cannot expand for; none of them leaves a job of that step.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_StepCannotExpand()
        {
            await AssertStepCannotExpandAsync("empty", NodeJobReason.EmptyCollection);
            await AssertStepCannotExpandAsync("fanOut", NodeJobReason.FanOutLimitExceeded);
            await AssertStepCannotExpandAsync("quota", NodeJobReason.QuotaExceeded);
            await AssertStepCannotExpandAsync("disabled", NodeJobReason.PackageDisabled);
            await AssertStepCannotExpandAsync("missing", NodeJobReason.ArtifactMissing);
            await AssertStepCannotExpandAsync("deadline", NodeJobReason.DeadlineExceeded);
        }

        private static async Task AssertStepCannotExpandAsync(string change, NodeJobReason nodeJobReason)
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            string sha256_Model = await InsertWorkflowArtifactAsync(npgsqlConnection, 1, "model", "A.Model");
            Guid workflowId = (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"), TestWorkflow(), sha256_Model)).WorkflowId!.Value;
            NodeWorkflowFiles nodeWorkflowFiles = TestWorkflowFiles();
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles);
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "variants", "models", "A.Model", change switch { "empty" => 0, "fanOut" => 2001, _ => 2 });

            string sha256 = WorkflowHash($"{workflowId}variants0");
            nodeWorkflowFiles.Elements[sha256] = change == "missing" ? null : TestWorkflowElements("element", 2);
            string? commandText = change switch
            {
                "quota" => $"UPDATE {TableName.Artifact} SET stored_bytes = {(20 * DiGi.Node.Constants.Limit.GigabyteBytes) - (1024 * 1024)} WHERE sha256 = '{sha256}';",
                "disabled" => $"UPDATE {TableName.Package} SET disabled_at = now() WHERE name = 'simulate';",
                "deadline" => $"UPDATE {TableName.Workflow} SET created_at = now() - interval '7 days 1 minute';",
                _ => null,
            };
            if (commandText is not null)
            {
                await ExecuteAsync(npgsqlConnection, commandText);
            }

            NodeWorkflowAdvanceResult nodeWorkflowAdvanceResult = await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles);

            Assert.Equal((NodeWorkflowStatus.Failed, nodeJobReason), (nodeWorkflowAdvanceResult.Status, nodeWorkflowAdvanceResult.Reason));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job));
            Assert.Equal("0", await WorkflowReservedAsync(npgsqlConnection, workflowId));
        }

        /// <summary>
        /// Verifies a step that may run over nothing: it ends without a job, and the next one is told that nothing was expected.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_EmptyCollectionAllowed()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            string sha256_Model = await InsertWorkflowArtifactAsync(npgsqlConnection, 1, "model", "A.Model");
            Guid workflowId = (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"), TestWorkflow(allowEmpty: true), sha256_Model)).WorkflowId!.Value;
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "variants", "models", "A.Model", 0);

            Assert.Equal(1, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles())).JobCount);

            Assert.Equal("compare=3 simulate=10 variants=10", await WorkflowStepsAsync(npgsqlConnection, workflowId));
            Assert.Equal("0,0", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', input #>> '{{Inputs,0,ExpectedCount}}', input #>> '{{Inputs,0,ActualCount}}') FROM {TableName.Job} WHERE step_id = 'compare'"));
        }

        /// <summary>
        /// Verifies batches over a collection the workflow was started with: whole ones and the rest, counted in elements.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_Batches()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            string sha256_Models = await InsertWorkflowArtifactAsync(npgsqlConnection, 1, "models", "A.Model", 5);
            NodeWorkflow nodeWorkflow = TestWorkflow("$params.model", 2);
            Dictionary<string, PackageManifest> packageManifests = WorkflowManifests().ToDictionary(x => x.Name!);
            Dictionary<string, NodeArtifactItem> nodeArtifactItems = (await npgsqlConnection.NodeArtifactItemsAsync(1, [sha256_Models]))!;
            Assert.Equal(4 * 1024 * 1024, nodeWorkflow.NodeWorkflowReservedBytes(packageManifests, $"{{\"model\":\"{sha256_Models}\"}}", nodeArtifactItems));

            Guid workflowId = (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"), nodeWorkflow, sha256_Models)).WorkflowId!.Value;
            NodeWorkflowFiles nodeWorkflowFiles = TestWorkflowFiles();
            nodeWorkflowFiles.Elements[sha256_Models] = TestWorkflowElements("element", 5);

            Assert.Equal(3, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, nodeWorkflowFiles)).JobCount);
            Assert.Equal("0:2:2 2:2:2 4:1:1", await ScalarAsync(npgsqlConnection, $"SELECT string_agg(concat_ws(':', element_index, element_count, cardinality(input_artifacts)), ' ' ORDER BY element_index) FROM {TableName.Job}"));

            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "simulate", "result", "A.Result", 1, 2);
            Assert.Equal(1, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles())).JobCount);
            Assert.Equal("5,4", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', input #>> '{{Inputs,0,ExpectedCount}}', input #>> '{{Inputs,0,ActualCount}}') FROM {TableName.Job} WHERE step_id = 'compare'"));
        }

        /// <summary>
        /// Verifies that results are used again only for the same account and only while their files exist, that their references are renewed, and that the time says when they were first made.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_ReusesResults()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await InsertWorkflowPackagesAsync(npgsqlConnection, true);
            string sha256_Model = await InsertWorkflowArtifactAsync(npgsqlConnection, 1, "model", "A.Model");
            await InsertWorkflowArtifactAsync(npgsqlConnection, 2, "model", "A.Model");
            NodeWorkflow nodeWorkflow = TestWorkflow("$params.model");

            Guid workflowId = (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"), nodeWorkflow, sha256_Model)).WorkflowId!.Value;
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "simulate", "result", "A.Result");
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            await FinishWorkflowJobsAsync(npgsqlConnection, workflowId, "compare", "table", null);
            Assert.Equal(NodeWorkflowStatus.Succeeded, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles())).Status);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET finished_at = now() - interval '3 days'; UPDATE {TableName.ArtifactReference} SET expires_at = now() - interval '1 minute' WHERE role = 2;");

            // The file of the comparison is gone, so only the simulation is used again.
            string sha256_Table = WorkflowHash($"{workflowId}compare0");
            Guid workflowId_Again = (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"), nodeWorkflow, sha256_Model)).WorkflowId!.Value;
            NodeWorkflowAdvanceResult nodeWorkflowAdvanceResult = await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId_Again, TestWorkflowFiles(x => x != sha256_Table));
            Assert.Equal((NodeWorkflowStatus.Running, 1), (nodeWorkflowAdvanceResult.Status, nodeWorkflowAdvanceResult.JobCount));
            Assert.Equal("compare=3 simulate=10", await WorkflowStepsAsync(npgsqlConnection, workflowId_Again));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, "role = 2 AND expires_at IS NULL"));
            NodeWorkflowStepResult nodeWorkflowStepResult = (await npgsqlConnection.NodeWorkflowDetailsResultAsync(workflowId_Again, 1))!.Steps![0];
            Assert.Equal(1, nodeWorkflowStepResult.ReusedCount);
            Assert.InRange(nodeWorkflowStepResult.ReusedFrom!.Value, DateTimeOffset.UtcNow.AddDays(-3).AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(-3).AddMinutes(5));

            // With every file there the whole workflow ends in one step and makes no job.
            Guid workflowId_Whole = (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"), nodeWorkflow, sha256_Model)).WorkflowId!.Value;
            nodeWorkflowAdvanceResult = await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId_Whole, TestWorkflowFiles());
            Assert.Equal((NodeWorkflowStatus.Succeeded, "0"), (nodeWorkflowAdvanceResult.Status, await CountAsync(npgsqlConnection, TableName.Job, $"workflow_id = '{workflowId_Whole}' AND reused_at IS NULL")));

            Guid workflowId_Other = (await StartTestWorkflowAsync(npgsqlConnection, new NodeUser(2, "d@e.f"), nodeWorkflow, sha256_Model)).WorkflowId!.Value;
            Assert.Equal(1, (await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId_Other, TestWorkflowFiles())).JobCount);
        }

        /// <summary>
        /// Verifies the end of a job of a step: without the output its package promises it failed, with it the job keeps which artifacts it gave; and that no step is given out while the disk is full.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_JobOutputs()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await MapTestWorkflowAsync(npgsqlConnection, nodeUser);

            Assert.False(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild, isStepAllowed: false));
            Assert.True(await npgsqlConnection.HasClaimableNodeJobAsync(nodeId, minimumWindowsBuild));
            Assert.Null((await npgsqlConnection.ClaimNodeJobAsync(nodeId, "hash", testUserDirectory, minimumWindowsBuild, isStepAllowed: false)).NodeJob);

            NodeJob nodeJob = (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!;
            Assert.Equal(NodeTransitionOutcome.Done, (await CompleteAsync(npgsqlConnection, nodeId, nodeJob.Id, nodeJob.ClaimId!.Value)).Outcome);
            Assert.Equal($"11,{(int)NodeJobReason.OutputMismatch}", await JobAsync(npgsqlConnection, nodeJob.Id, "status, reason"));
            Assert.Equal(NodeTransitionOutcome.Repeated, (await CompleteAsync(npgsqlConnection, nodeId, nodeJob.Id, nodeJob.ClaimId!.Value)).Outcome);

            nodeJob = (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!;
            string sha256 = await InsertWorkflowArtifactAsync(npgsqlConnection, nodeUser.UserId, "result", "A.Result");
            for (int i = 0; i < 2; i++)
            {
                await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.ArtifactUpload} (id, user_id, job_id, claim_id, output_name, kind, sha256, committed_at) VALUES (gen_random_uuid(), {nodeUser.UserId}, '{nodeJob.Id}', '{nodeJob.ClaimId}', 'result', 1, '{sha256}', now());");
            }

            Assert.Equal(NodeTransitionOutcome.Done, (await CompleteAsync(npgsqlConnection, nodeId, nodeJob.Id, nodeJob.ClaimId!.Value)).Outcome);
            Assert.Equal($"10,0,{{\"result\": [\"{sha256}\"]}},{sha256}", await JobAsync(npgsqlConnection, nodeJob.Id, "status, reason, outputs, output_artifacts[1]"));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.ArtifactReference, $"sha256 = '{sha256}' AND expires_at IS NULL"));
        }

        /// <summary>
        /// Verifies that an artifact without a date gets one once no running workflow of its account uses it, whoever else does.
        /// </summary>
        [MediumSkippableFact]
        public async Task WorkflowRun_ReleasesArtifacts()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid workflowId = await MapTestWorkflowAsync(npgsqlConnection, new NodeUser(1, "a@b.c"));
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.ArtifactReference} (owner_user_id, sha256, role) VALUES (2, '{WorkflowHash("model")}', 1);");
            List<NodeSettingResult>? nodeSettingResults = await npgsqlConnection.NodeSettingResultsAsync(null);

            Assert.Equal(1, await npgsqlConnection.ReleaseNodeWorkflowArtifactsAsync(nodeSettingResults));
            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT owner_user_id FROM {TableName.ArtifactReference} WHERE expires_at IS NOT NULL"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Workflow} SET status = 12 WHERE id = '{workflowId}';");
            Assert.Equal(5, await npgsqlConnection.ReleaseNodeWorkflowArtifactsAsync(nodeSettingResults));
        }

        /// <summary>
        /// Verifies the checks of the values a workflow is started with, each reported with its step.
        /// </summary>
        /// <param name="change">What is wrong.</param>
        /// <param name="message">A part of the message, or null when nothing is wrong.</param>
        [Theory]
        [InlineData("valid", null)]
        [InlineData("prefix", null)]
        [InlineData("number", "must hold the id of an artifact")]
        [InlineData("unknown", "names an unknown artifact")]
        [InlineData("file", "must name objects")]
        [InlineData("type", "of a type that the input 'model' does not take")]
        [InlineData("several", "must name exactly one element")]
        [InlineData("count", "Step 'variants': ")]
        public void NodeWorkflowInputErrors_Values(string change, string? message)
        {
            string sha256 = WorkflowHash("model");
            NodeArtifactItem nodeArtifactItem = change switch
            {
                "file" => new NodeArtifactItem(sha256, NodeArtifactKind.File, null, null, "text/csv", "a.csv"),
                "type" => new NodeArtifactItem(sha256, NodeArtifactKind.Object, ["A.Other"], 1, null, null),
                "several" => new NodeArtifactItem(sha256, NodeArtifactKind.Object, ["A.Model"], 2, null, null),
                _ => new NodeArtifactItem(sha256, NodeArtifactKind.Object, ["A.Model"], 1, null, null),
            };
            string model = change switch { "prefix" => $"\"sha256:{sha256}\"", "number" => "5", _ => $"\"{sha256}\"" };
            string count = change == "count" ? "\"many\"" : "3";

            List<string> errors = TestWorkflow().NodeWorkflowInputErrors(WorkflowManifests().ToDictionary(x => x.Name!), $"{{\"model\":{model},\"count\":{count}}}", change == "unknown" ? [] : new Dictionary<string, NodeArtifactItem>() { [sha256] = nodeArtifactItem });

            if (message is null)
            {
                Assert.Empty(errors);
                return;
            }

            Assert.Contains(message, Assert.Single(errors), StringComparison.Ordinal);
        }
    }
}
