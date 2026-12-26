using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        // One machine, one signed script and one token that asks to run it.
        private static async Task<(NodeUser NodeUser, Guid NodeId, Guid PackageId, PackageManifest PackageManifest, Guid AccessTokenId)> AiSetupAsync(NpgsqlConnection npgsqlConnection, TestUserDirectory testUserDirectory)
        {
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            PackageManifest packageManifest = TestPackageManifest("digi.fact.ai");
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection, packageManifest);

            return (nodeUser, nodeId, packageId, packageManifest, Guid.NewGuid());
        }

        private static NodeAiRun AiRun(Guid accessTokenId, PackageManifest packageManifest, Guid nodeId)
        {
            return new NodeAiRun(NodeJobCreator.AccessToken, accessTokenId, "Desktop", "Because.", NodePermissionAction.RunOnOwnMachines, [packageManifest], [nodeId]);
        }

        private static async Task<(NodeInsertOutcome Outcome, Guid JobId)> InsertAiJobAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, Guid packageId, Guid? nodeId, NodeAiRun nodeAiRun)
        {
            NodeJob nodeJob = TestNodeJob(nodeUser, packageId, nodeId);
            NodeJobInsertResult nodeJobInsertResult = await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.AccessToken, null, null, null, minimumWindowsBuild, nodeAiRun);

            return (nodeJobInsertResult.Outcome, nodeJob.Id);
        }

        private static async Task<NodeAiOutcome> SetTokenModeAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, Guid accessTokenId, NodePermissionMode nodePermissionMode, IEnumerable<NodePermissionChoice>? nodePermissionChoices = null)
        {
            return (await npgsqlConnection.SetNodeAiPermissionAsync(nodeUser, NodePermissionSubject.AccessToken, accessTokenId, "Desktop", new NodePermissionSettings(nodePermissionMode, nodePermissionChoices, null, null), true, false)).Outcome;
        }

        /// <summary>
        /// Verifies that a job a token asks for waits for the user's answer, is never claimed while it waits, and is claimed after Run (19 §5).
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_WaitingJob_IsClaimedOnlyAfterApproval()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid packageId, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);

            (NodeInsertOutcome nodeInsertOutcome, Guid jobId) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, AiRun(accessTokenId, packageManifest, nodeId));

            Assert.Equal(NodeInsertOutcome.Inserted, nodeInsertOutcome);
            Assert.Equal($"6,{accessTokenId}", await JobAsync(npgsqlConnection, jobId, "status::text || ',' || access_token_id::text"));
            Assert.Null((await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.ApprovalRequested));

            Assert.Equal(NodeAiOutcome.Done, (await npgsqlConnection.ApproveNodeJobAsync(jobId, nodeUser, NodeJobTarget.Node, nodeId, packageManifest, [nodeId], null, false, minimumWindowsBuild)).Outcome);
            Assert.Equal(NodeAiOutcome.Repeated, (await npgsqlConnection.ApproveNodeJobAsync(jobId, nodeUser, NodeJobTarget.Node, nodeId, packageManifest, [nodeId], null, false, minimumWindowsBuild)).Outcome);
            Assert.Equal(jobId, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);
        }

        /// <summary>
        /// Verifies that an answer checks the rules again, that Deny ends a waiting job, and that "Always allow" lets the next run of the same script on the same machine start at once and stores the model that asked (D117).
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_Answer_ChecksTheRulesAgain()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid packageId, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);
            NodeAiRun nodeAiRun = AiRun(accessTokenId, packageManifest, nodeId);

            (_, Guid jobId) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);
            Assert.Equal(NodeAiOutcome.Done, await SetTokenModeAsync(npgsqlConnection, nodeUser, accessTokenId, NodePermissionMode.ReadOnly));

            Assert.Equal(NodeAiOutcome.AiDenied, (await npgsqlConnection.ApproveNodeJobAsync(jobId, nodeUser, NodeJobTarget.Node, nodeId, packageManifest, [nodeId], null, false, minimumWindowsBuild)).Outcome);
            Assert.Equal("6", await JobAsync(npgsqlConnection, jobId, "status::text"));
            Assert.Equal(NodeInsertOutcome.AiDenied, (await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun)).Outcome);

            Assert.Equal(NodeAiOutcome.Done, await npgsqlConnection.DenyNodeJobAsync(jobId, nodeUser.UserId));
            Assert.Equal($"12,{(int)NodeJobReason.ApprovalDenied}", await JobAsync(npgsqlConnection, jobId, "status::text || ',' || reason::text"));

            Assert.Equal(NodeAiOutcome.Done, await SetTokenModeAsync(npgsqlConnection, nodeUser, accessTokenId, NodePermissionMode.AskMe));
            (_, Guid jobId_Always) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);
            // The Assistant's host is what will name the model; the rule keeps what the job holds.
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_by_model = 'My Claude', created_by_model_id = '11111111-1111-1111-1111-111111111111' WHERE id = '{jobId_Always}';");
            Assert.Equal(NodeAiOutcome.Done, (await npgsqlConnection.ApproveNodeJobAsync(jobId_Always, nodeUser, NodeJobTarget.Node, nodeId, packageManifest, [nodeId], null, true, minimumWindowsBuild)).Outcome);

            Assert.Equal("My Claude,11111111-1111-1111-1111-111111111111", await ScalarAsync(npgsqlConnection, $"SELECT (settings->'Rules'->0->>'CreatedByModel') || ',' || (settings->'Rules'->0->>'CreatedByModelId') FROM {TableName.AiPermission} WHERE access_token_id = '{accessTokenId}';"));

            (_, Guid jobId_Next) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);
            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId_Next, "status::text"));
        }

        /// <summary>
        /// Verifies the pause switch (19 §3): waiting requests end, new ones are refused, existing jobs go on unless they are to be cancelled, and resuming needs a fresh session.
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_Pause_EndsWaitingRequests()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid packageId, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);
            NodeAiRun nodeAiRun = AiRun(accessTokenId, packageManifest, nodeId);

            (_, Guid jobId_Queued) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);
            await npgsqlConnection.ApproveNodeJobAsync(jobId_Queued, nodeUser, NodeJobTarget.Node, nodeId, packageManifest, [nodeId], null, false, minimumWindowsBuild);
            (_, Guid jobId_Waiting) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);

            Assert.Equal(NodeAiOutcome.Done, (await npgsqlConnection.SetNodeAiPauseAsync(nodeUser.UserId, true, false, false)).Outcome);
            Assert.Equal($"12,{(int)NodeJobReason.AiPaused}", await JobAsync(npgsqlConnection, jobId_Waiting, "status::text || ',' || reason::text"));
            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId_Queued, "status::text"));
            Assert.Equal(NodeInsertOutcome.AiPaused, (await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun)).Outcome);

            Assert.Equal(NodeAiOutcome.Done, (await npgsqlConnection.SetNodeAiPauseAsync(nodeUser.UserId, true, true, false)).Outcome);
            Assert.Equal("12", await JobAsync(npgsqlConnection, jobId_Queued, "status::text"));

            Assert.Equal(NodeAiOutcome.SessionNotFresh, (await npgsqlConnection.SetNodeAiPauseAsync(nodeUser.UserId, false, false, false)).Outcome);
            Assert.Equal(NodeAiOutcome.Done, (await npgsqlConnection.SetNodeAiPauseAsync(nodeUser.UserId, false, false, true)).Outcome);
            Assert.Equal(NodeInsertOutcome.Inserted, (await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun)).Outcome);
        }

        /// <summary>
        /// Verifies that a request older than the time the user chose is cancelled with <see cref="NodeJobReason.ApprovalExpired"/> by the sweep.
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_UnansweredRequest_Expires()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid packageId, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);

            (_, Guid jobId) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, AiRun(accessTokenId, packageManifest, nodeId));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '23 hours' WHERE id = '{jobId}';");
            await npgsqlConnection.SweepNodeJobsAsync(null, null);
            Assert.Equal("6", await JobAsync(npgsqlConnection, jobId, "status::text"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '25 hours' WHERE id = '{jobId}';");
            await npgsqlConnection.SweepNodeJobsAsync(null, null);
            Assert.Equal($"12,{(int)NodeJobReason.ApprovalExpired}", await JobAsync(npgsqlConnection, jobId, "status::text || ',' || reason::text"));
        }

        /// <summary>
        /// Verifies that the decision about a request closes with the request: at once with the answer of the user, and by the sweep when it ended another way. An open one stays, is mailed and is kept, a closed one is not mailed and goes with the other events (05 §5, 17 §2).
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_Decision_ClosesWithItsRequest()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid packageId, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);
            NodeAiRun nodeAiRun = AiRun(accessTokenId, packageManifest, nodeId);

            async Task<string?> OpenAsync() => await CountAsync(npgsqlConnection, TableName.Event, $"severity = {(int)NodeEventSeverity.Decision} AND resolved_at IS NULL");

            (_, Guid jobId_Approved) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);
            (_, Guid jobId_Denied) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);
            (_, Guid jobId_Expired) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);
            (_, Guid jobId_Waiting) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun);
            Assert.Equal("4", await OpenAsync());

            await npgsqlConnection.ApproveNodeJobAsync(jobId_Approved, nodeUser, NodeJobTarget.Node, nodeId, packageManifest, [nodeId], null, false, minimumWindowsBuild);
            Assert.Equal("3", await OpenAsync());
            Assert.Equal(NodeAiOutcome.Done, await npgsqlConnection.DenyNodeJobAsync(jobId_Denied, nodeUser.UserId));
            Assert.Equal("2", await OpenAsync());

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '25 hours' WHERE id = '{jobId_Expired}';");
            await npgsqlConnection.SweepNodeJobsAsync(null, null);
            await npgsqlConnection.SweepNodeAiAsync(null, null);
            Assert.Equal(jobId_Waiting.ToString(), await ScalarAsync(npgsqlConnection, $"SELECT job_id::text FROM {TableName.Event} WHERE severity = {(int)NodeEventSeverity.Decision} AND resolved_at IS NULL"));

            Assert.Equal([jobId_Waiting], (await npgsqlConnection.NodePendingMailEventsAsync())!.SelectMany(x => x.NodeEvents).Where(x => x.Severity == NodeEventSeverity.Decision).Select(x => x.JobId!.Value));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Event} SET created_at = now() - interval '100 days';");
            await npgsqlConnection.DeleteExpiredNodeDataAsync();
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"severity = {(int)NodeEventSeverity.Decision}"));
            Assert.Equal("1", await OpenAsync());
        }

        /// <summary>
        /// Verifies that a rule about one script counts for shared data as well (19 §4): Deny lets the run go ahead with private results and without a question, Ask asks although the choice for all scripts is Deny.
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_SharedData_RuleOfOneScript()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid _, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);
            NodeAiRun nodeAiRun = new(NodeJobCreator.AccessToken, accessTokenId, "Desktop", null, NodePermissionAction.RunOnOwnMachines, [packageManifest], [nodeId], true);

            foreach ((NodePermission nodePermission_All, NodePermission? nodePermission_Script, NodePermission nodePermission_Expected, bool sharedData) in new (NodePermission, NodePermission?, NodePermission, bool)[]
            {
                (NodePermission.Ask, null, NodePermission.Ask, true),
                (NodePermission.Ask, NodePermission.Deny, NodePermission.Allow, false),
                (NodePermission.Deny, NodePermission.Ask, NodePermission.Ask, true),
                (NodePermission.Deny, null, NodePermission.Allow, false),
            })
            {
                List<NodePermissionRule> nodePermissionRules = nodePermission_Script is NodePermission nodePermission
                    ? [new NodePermissionRule(NodePermissionAction.ChangeSharedData, packageManifest.Name, packageManifest.Trust, null, nodePermission, DateTimeOffset.UtcNow, null, null)]
                    : [];
                NodePermissionSettings nodePermissionSettings = new(NodePermissionMode.Custom, [new NodePermissionChoice(NodePermissionAction.RunOnOwnMachines, NodePermission.Allow), new NodePermissionChoice(NodePermissionAction.ChangeSharedData, nodePermission_All)], nodePermissionRules, null);
                Assert.Equal(NodeAiOutcome.Done, (await npgsqlConnection.SetNodeAiPermissionAsync(nodeUser, NodePermissionSubject.AccessToken, accessTokenId, "Desktop", nodePermissionSettings, true, false)).Outcome);

                NodeAiDecision nodeAiDecision = await npgsqlConnection.NodeAiDecisionAsync(nodeUser.UserId, nodeAiRun);
                Assert.Equal((nodePermission_Expected, sharedData), (nodeAiDecision.Permission, nodeAiDecision.SharedData));
            }
        }

        /// <summary>
        /// Verifies that a machine paired after the answer does not get a job for "any of my machines": the allowed machines are fixed with the answer (19 §4).
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_MachinePairedLater_DoesNotGetTheJob()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid packageId, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);
            Assert.Equal(NodeAiOutcome.Done, await SetTokenModeAsync(npgsqlConnection, nodeUser, accessTokenId, NodePermissionMode.AutomaticOwnMachines));

            (_, Guid jobId) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, null, AiRun(accessTokenId, packageManifest, nodeId));
            Guid nodeId_Later = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);

            Assert.Equal("1", await JobAsync(npgsqlConnection, jobId, "status::text"));
            Assert.Null((await ClaimAsync(npgsqlConnection, nodeId_Later, testUserDirectory)).NodeJob);
            Assert.Equal(jobId, (await ClaimAsync(npgsqlConnection, nodeId, testUserDirectory)).NodeJob!.Id);
        }

        /// <summary>
        /// Verifies the limit of waiting requests of a subject: the 21st is refused, also when the others are older than an hour.
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_WaitingRequests_AreLimited()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid packageId, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);
            NodeAiRun nodeAiRun = AiRun(accessTokenId, packageManifest, nodeId);

            for (int i = 0; i < DiGi.Node.Constants.Limit.AiWaitingRequests; i++)
            {
                Assert.Equal(NodeInsertOutcome.Inserted, (await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun)).Outcome);
            }

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '2 hours';");

            Assert.Equal(NodeInsertOutcome.LimitReached, (await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, nodeAiRun)).Outcome);
            Assert.Equal(DiGi.Node.Constants.Limit.AiWaitingRequests.ToString(CultureInfo.InvariantCulture), await CountAsync(npgsqlConnection, TableName.Job));
        }

        /// <summary>
        /// Verifies that a workflow of a token waits as a whole with no job before the answer, and that a third running workflow of one subject is refused.
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_Workflow_WaitsAsOneRequest_AndIsLimited()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await InsertWorkflowPackagesAsync(npgsqlConnection);
            string sha256 = await InsertWorkflowArtifactAsync(npgsqlConnection, nodeUser.UserId, "model", "A.Model");
            Guid accessTokenId = Guid.NewGuid();
            List<PackageManifest> packageManifests = [.. WorkflowManifests(false)];

            async Task<NodeWorkflowInsertResult> StartAsync()
            {
                NodeWorkflow nodeWorkflow = TestWorkflow();
                NodeWorkflowRun nodeWorkflowRun = new(Guid.NewGuid(), nodeUser, null, nodeWorkflow, "hash", $"{{\"model\":\"{sha256}\",\"count\":3}}", NodeJobTarget.OwnNodes, null, NodeJobCreator.AccessToken, nodeWorkflow.Steps!.ToDictionary(x => x.Id!, x => WorkflowHash(x.PackageName!)));
                NodeAiRun nodeAiRun = new(NodeJobCreator.AccessToken, accessTokenId, "Desktop", null, NodePermissionAction.RunOnOwnMachines, packageManifests, [nodeId]);

                return await npgsqlConnection.InsertNodeWorkflowAsync(nodeWorkflowRun, 0, nodeAiRun);
            }

            Guid workflowId = (await StartAsync()).WorkflowId!.Value;
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());

            Assert.Equal("6", await ScalarAsync(npgsqlConnection, $"SELECT status::text FROM {TableName.Workflow} WHERE id = '{workflowId}'"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job));

            Assert.Equal(NodeAiOutcome.Done, await npgsqlConnection.ApproveNodeWorkflowAsync(workflowId, nodeUser, NodeJobTarget.OwnNodes, null, packageManifests, [nodeId], false, false));
            await npgsqlConnection.AdvanceNodeWorkflowAsync(workflowId, TestWorkflowFiles());
            Assert.NotEqual("0", await CountAsync(npgsqlConnection, TableName.Job));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event, $"severity = {(int)NodeEventSeverity.Decision} AND resolved_at IS NULL"));

            Assert.Equal(NodeAiOutcome.Done, await SetTokenModeAsync(npgsqlConnection, nodeUser, accessTokenId, NodePermissionMode.AutomaticOwnMachines));
            Assert.Equal(NodeInsertOutcome.Inserted, (await StartAsync()).Outcome);
            Assert.Equal(NodeInsertOutcome.LimitReached, (await StartAsync()).Outcome);
        }

        /// <summary>
        /// Verifies that a token is told about once with a Security event, and that the waiting requests and the permissions of a token that is gone end with it.
        /// </summary>
        [MediumSkippableFact]
        public async Task Ai_AccessTokens_ToldOnce_AndCleanedUp()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            (NodeUser nodeUser, Guid nodeId, Guid packageId, PackageManifest packageManifest, Guid accessTokenId) = await AiSetupAsync(npgsqlConnection, testUserDirectory);
            NodeAccessToken nodeAccessToken = new(accessTokenId, nodeUser.UserId, nodeUser.Email, "Desktop", "node.run", DateTimeOffset.UtcNow);

            (_, Guid jobId) = await InsertAiJobAsync(npgsqlConnection, nodeUser, packageId, nodeId, AiRun(accessTokenId, packageManifest, nodeId));
            Assert.Equal(NodeAiOutcome.Done, await SetTokenModeAsync(npgsqlConnection, nodeUser, accessTokenId, NodePermissionMode.ReadOnly));

            Assert.Equal(1, (await npgsqlConnection.SweepNodeAiAsync([nodeUser.UserId], [nodeAccessToken]))!.Value.NoticeCount);
            Assert.Equal(0, (await npgsqlConnection.SweepNodeAiAsync([nodeUser.UserId], [nodeAccessToken]))!.Value.NoticeCount);
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"type = {(int)NodeEventType.AccessTokenCreated} AND severity = {(int)NodeEventSeverity.Security}"));

            // Tokens that could not be read say nothing about any token.
            await npgsqlConnection.SweepNodeAiAsync([nodeUser.UserId], null);
            Assert.Equal("6", await JobAsync(npgsqlConnection, jobId, "status::text"));

            await npgsqlConnection.SweepNodeAiAsync([nodeUser.UserId], []);
            Assert.Equal($"12,{(int)NodeJobReason.AccessRevoked}", await JobAsync(npgsqlConnection, jobId, "status::text || ',' || reason::text"));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.AiPermission));
        }
    }
}
