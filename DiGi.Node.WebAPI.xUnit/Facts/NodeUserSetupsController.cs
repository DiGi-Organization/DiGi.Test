using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves <c>node/user/setups</c> (25 §6, D130): a setup is saved from a form, a job or a workflow run; a name has at most 60 characters and the parameters at most 256 KiB; an account holds 50; only the user's own session changes one, a token reads it, and another account sees nothing.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserSetupsController_SaveChangeDelete()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            await ExecuteAsync(npgsqlConnection, "TRUNCATE node.run_setup");

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Other = SessionOf(nodeWebAPIHost, nodeUser_Other);
            string token_Run = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRun);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "SetupFact", "1.0.0", null, null, null, null);
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}");
            string parametersJson = $"{{\"models\":\"{sha256}\"}}";

            static NodeRunSetupRequest Form(string? name, Guid packageId_Form, string parametersJson_Form = "{\"a\":1}")
            {
                return new NodeRunSetupRequest(name, null, null, packageId_Form, null, null, parametersJson_Form, NodeJobTarget.OwnNodes, null);
            }

            // From a form, from a job and from a workflow run.
            NodeRunSetupResult nodeRunSetupResult;
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/setups", token, Form(" Kraków, all radii ", packageId)))
            {
                nodeRunSetupResult = await ReadAsync<NodeRunSetupResult>(httpResponseMessage);
            }

            Guid setupId = nodeRunSetupResult.NodeRunSetup!.Id;
            Assert.Equal(("Kraków, all radii", "SetupFact", "1.0.0"), (nodeRunSetupResult.NodeRunSetup.Name, nodeRunSetupResult.NodeRunSetup.PackageName, nodeRunSetupResult.Version));
            Assert.Equal(packageId, nodeRunSetupResult.PackageId);
            Assert.Empty(nodeRunSetupResult.Differences!);

            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/setups", token, new NodeRunSetupRequest("From a job", jobId, null, null, null, null, null, NodeJobTarget.Undefined, null)))
            {
                NodeRunSetupResult nodeRunSetupResult_Job = await ReadAsync<NodeRunSetupResult>(httpResponseMessage);
                Assert.Equal((jobId, nodeId, NodeJobTarget.Node), (nodeRunSetupResult_Job.NodeRunSetup!.LastJobId!.Value, nodeRunSetupResult_Job.NodeRunSetup.NodeId!.Value, nodeRunSetupResult_Job.NodeRunSetup.Target));
                Assert.NotNull(nodeRunSetupResult_Job.LastJobStatus);
                Assert.Empty(nodeRunSetupResult_Job.Differences!);
            }

            Guid workflowId;
            using (HttpResponseMessage httpResponseMessage = await StartWorkflowAsync(nodeWebAPIHost, token, sha256))
            {
                workflowId = (await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage)).Id;
            }

            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/setups", token, new NodeRunSetupRequest("From a workflow", null, workflowId, null, null, null, null, NodeJobTarget.Undefined, null)))
            {
                NodeRunSetupResult nodeRunSetupResult_Workflow = await ReadAsync<NodeRunSetupResult>(httpResponseMessage);
                Assert.Equal(("study", "1.0.0", workflowId), (nodeRunSetupResult_Workflow.NodeRunSetup!.WorkflowName, nodeRunSetupResult_Workflow.Version, nodeRunSetupResult_Workflow.NodeRunSetup.LastWorkflowId!.Value));
                Assert.NotNull(nodeRunSetupResult_Workflow.LastWorkflowStatus);
                Assert.Empty(nodeRunSetupResult_Workflow.Differences!);
            }

            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/setups", token, new NodeRunSetupRequest("A workflow from a form", null, null, null, "study", "1.0.0", parametersJson, NodeJobTarget.OwnNodes, null)))
            {
                Assert.Equal("study", (await ReadAsync<NodeRunSetupResult>(httpResponseMessage)).NodeRunSetup!.WorkflowName);
            }

            // The limits of a name, of the parameters and of the request.
            Task<HttpResponseMessage> CreateAsync(NodeRunSetupRequest nodeRunSetupRequest)
            {
                return SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/setups", token, nodeRunSetupRequest);
            }

            await AssertDoneAsync(CreateAsync(Form(new string('n', 60), packageId)));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, CreateAsync(Form(new string('n', 61), packageId)));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, CreateAsync(Form("  ", packageId)));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, CreateAsync(Form("Too large", packageId, $"{{\"a\":\"{new string('x', Limit.InputJsonBytes)}\"}}")));
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, CreateAsync(Form("Kraków, all radii", packageId)));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, CreateAsync(new NodeRunSetupRequest("Two sources", jobId, workflowId, null, null, null, null, NodeJobTarget.Undefined, null)));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, CreateAsync(new NodeRunSetupRequest("No machine", null, null, packageId, null, null, "{}", NodeJobTarget.Node, Guid.NewGuid())));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, CreateAsync(new NodeRunSetupRequest("Parameters", null, null, null, "study", "1.0.0", "{}", NodeJobTarget.OwnNodes, null)));

            // Another account has nothing of it.
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/setups/{setupId}/update", token_Other, new NodeRunSetupRequest("Mine now", null, null, null, null, null, null, NodeJobTarget.Undefined, null)));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Delete, $"node/user/setups?id={setupId}", token_Other));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/setups", token_Other, new NodeRunSetupRequest("Their job", jobId, null, null, null, null, null, NodeJobTarget.Undefined, null)));
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/setups", token_Other))
            {
                Assert.Empty((await ReadAsync<NodeRunSetupsResult>(httpResponseMessage)).NodeRunSetups!);
            }

            // A token reads and cannot write; the assistant reads and cannot write.
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/setups", token_Run))
            {
                Assert.Equal(5, (await ReadAsync<NodeRunSetupsResult>(httpResponseMessage)).NodeRunSetups!.Count);
            }

            foreach ((HttpMethod httpMethod, string route) in new[] { (HttpMethod.Post, "node/user/setups"), (HttpMethod.Post, $"node/user/setups/{setupId}/update"), (HttpMethod.Delete, $"node/user/setups?id={setupId}") })
            {
                using HttpResponseMessage httpResponseMessage_Token = await SendUserAsync(nodeWebAPIHost, httpMethod, route, token_Run, Form("By a token", packageId));
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Token.StatusCode);
                await AssertRefusedAsync(HttpStatusCode.Forbidden, NodeErrorCode.NotForModels, SendUserAsync(nodeWebAPIHost, httpMethod, route, token, Form("By the assistant", packageId), DiGi.Node.Constants.HeaderName.SubjectAssistant));
            }

            // A change of the name keeps what runs; a change of what runs keeps the name.
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/setups/{setupId}/update", token, new NodeRunSetupRequest("Kraków", null, null, null, null, null, null, NodeJobTarget.Undefined, null)))
            {
                NodeRunSetup nodeRunSetup = (await ReadAsync<NodeRunSetupResult>(httpResponseMessage)).NodeRunSetup!;
                Assert.Equal(("Kraków", "SetupFact", NodeJobTarget.OwnNodes), (nodeRunSetup.Name, nodeRunSetup.PackageName, nodeRunSetup.Target));
            }

            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/setups/{setupId}/update", token, Form(null, packageId, "{\"a\":2}")))
            {
                NodeRunSetup nodeRunSetup = (await ReadAsync<NodeRunSetupResult>(httpResponseMessage)).NodeRunSetup!;
                Assert.Equal("Kraków", nodeRunSetup.Name);
                Assert.Contains("2", nodeRunSetup.ParametersJson!, StringComparison.Ordinal);
            }

            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.Conflict, SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/setups/{setupId}/update", token, new NodeRunSetupRequest("From a job", null, null, null, null, null, null, NodeJobTarget.Undefined, null)));

            await AssertDoneAsync(SendUserAsync(nodeWebAPIHost, HttpMethod.Delete, $"node/user/setups?id={setupId}", token));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, SendUserAsync(nodeWebAPIHost, HttpMethod.Delete, $"node/user/setups?id={setupId}", token));

            // The most an account holds is 50.
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.run_setup (id, user_id, name, package_name, trust, version, parameters, target) SELECT gen_random_uuid(), {nodeUser.UserId}, 'filler ' || i, 'SetupFact', 1, '1.0.0', '{{}}', 1 FROM generate_series(1, 50 - (SELECT count(*)::int FROM node.run_setup WHERE user_id = {nodeUser.UserId})) i");
            await AssertRefusedAsync(HttpStatusCode.Conflict, NodeErrorCode.QuotaExceeded, CreateAsync(Form("The fifty-first", packageId)));
        }

        /// <summary>
        /// Proves the table of 25 §6: each line of it is reported by the list and keeps a run of the setup from starting anything; a run the user confirms after that starts and becomes the last time; a model changes nothing of the next click.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserSetupsController_WhatDiffersStartsNothing()
        {
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync(eCDsa);
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            await ExecuteAsync(npgsqlConnection, "TRUNCATE node.run_setup");

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Run = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRun);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "DiffersFact", "1.0.0", null, null, null, null);
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}");
            string parametersJson = $"{{\"models\":\"{sha256}\"}}";

            async Task<Guid> SaveAsync(NodeRunSetupRequest nodeRunSetupRequest)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/setups", token, nodeRunSetupRequest);
                return (await ReadAsync<NodeRunSetupResult>(httpResponseMessage)).NodeRunSetup!.Id;
            }

            async Task<NodeRunSetupResult> SetupAsync(Guid setupId)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/setups", token);
                return (await ReadAsync<NodeRunSetupsResult>(httpResponseMessage)).NodeRunSetups!.Single(x => x.NodeRunSetup!.Id == setupId);
            }

            async Task<List<NodeRunSetupChange>> ChangesAsync(Guid setupId)
            {
                return [.. (await SetupAsync(setupId)).Differences!.Select(x => x.Change)];
            }

            Task<HttpResponseMessage> RunJobAsync(Guid setupId, Guid packageId_Run, string inputJson = "{}", Guid? nodeId_Run = null, bool setupConfirmed = false, string? token_Caller = null)
            {
                return SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/jobs", token_Caller ?? token, new NodeJobCreateRequest(packageId_Run, nodeId_Run is null ? NodeJobTarget.OwnNodes : NodeJobTarget.Node, nodeId_Run, inputJson, Guid.NewGuid(), null, setupId, setupConfirmed));
            }

            Task<HttpResponseMessage> RunWorkflowAsync(Guid setupId, string name, string version, string parametersJson_Run)
            {
                return SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/workflows", token, new NodeWorkflowCreateRequest(name, version, parametersJson_Run, NodeJobTarget.OwnNodes, null, Guid.NewGuid(), null, false, setupId));
            }

            async Task<string?> RunCountAsync()
            {
                return await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', (SELECT count(*) FROM node.job WHERE user_id = {nodeUser.UserId}), (SELECT count(*) FROM node.workflow WHERE owner_user_id = {nodeUser.UserId}))");
            }

            async Task AssertStartsNothingAsync(Task<HttpResponseMessage> task, params NodeRunSetupChange[] nodeRunSetupChanges)
            {
                using HttpResponseMessage httpResponseMessage = await task;
                NodeRunSetupDiffersResult nodeRunSetupDiffersResult = await ReadAsync<NodeRunSetupDiffersResult>(httpResponseMessage, HttpStatusCode.Conflict);
                Assert.Equal(NodeErrorCode.SetupDiffers, nodeRunSetupDiffersResult.Code);
                Assert.Equal(nodeRunSetupChanges, nodeRunSetupDiffersResult.Differences!.Select(x => x.Change));
            }

            // Nothing differs: the setup starts at once and the run is its last one; a model's run is not.
            Guid setupId = await SaveAsync(new NodeRunSetupRequest("Job", null, null, packageId, null, null, "{}", NodeJobTarget.OwnNodes, null));
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, RunJobAsync(setupId, packageId, "{\"a\":1}"));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, RunJobAsync(Guid.NewGuid(), packageId));
            Assert.Equal("0,0", await RunCountAsync());

            using (HttpResponseMessage httpResponseMessage = await RunJobAsync(setupId, packageId, token_Caller: token_Run))
            {
                Assert.True(httpResponseMessage.IsSuccessStatusCode, await httpResponseMessage.Content.ReadAsStringAsync());
            }

            Assert.Null((await SetupAsync(setupId)).NodeRunSetup!.LastJobId);

            Guid jobId;
            using (HttpResponseMessage httpResponseMessage = await RunJobAsync(setupId, packageId))
            {
                jobId = (await ReadAsync<NodeJob>(httpResponseMessage)).Id;
            }

            Assert.Equal(jobId, (await SetupAsync(setupId)).NodeRunSetup!.LastJobId);

            // A newer version of the script, whose parameters ask for more.
            Guid packageId_New = await InsertUserRoutePackageAsync(npgsqlConnection, "DiffersFact", "2.0.0", """{"type":"object","required":["a"]}""", null, null, null);
            Assert.Equal([NodeRunSetupChange.NewVersion, NodeRunSetupChange.Parameters], await ChangesAsync(setupId));
            string? runCount = await RunCountAsync();
            await AssertStartsNothingAsync(RunJobAsync(setupId, packageId_New), NodeRunSetupChange.NewVersion, NodeRunSetupChange.Parameters);
            await AssertStartsNothingAsync(RunJobAsync(setupId, packageId_New, setupConfirmed: true, token_Caller: token_Run), NodeRunSetupChange.NewVersion, NodeRunSetupChange.Parameters);
            Assert.Equal(runCount, await RunCountAsync());

            using (HttpResponseMessage httpResponseMessage = await RunJobAsync(setupId, packageId_New, "{\"a\":1}", setupConfirmed: true))
            {
                await ReadAsync<NodeJob>(httpResponseMessage);
            }

            // The version is now the one of the last time; the stored parameters are still the old ones until the user saves the new.
            Assert.Equal([NodeRunSetupChange.Parameters], await ChangesAsync(setupId));

            // A machine that is gone.
            Guid setupId_Machine = await SaveAsync(new NodeRunSetupRequest("Machine", null, null, packageId_New, null, null, "{\"a\":1}", NodeJobTarget.Node, nodeId));
            Assert.Empty(await ChangesAsync(setupId_Machine));
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node_access SET revoked_at = now() WHERE node_id = '{nodeId}'; UPDATE node.node SET revoked_at = now() WHERE id = '{nodeId}';");
            Assert.Equal([NodeRunSetupChange.Machine], await ChangesAsync(setupId_Machine));
            runCount = await RunCountAsync();
            await AssertStartsNothingAsync(RunJobAsync(setupId_Machine, packageId_New, "{\"a\":1}", nodeId), NodeRunSetupChange.Machine);
            Assert.Equal(runCount, await RunCountAsync());

            // An input file that is no longer stored.
            Guid setupId_Workflow = await SaveAsync(new NodeRunSetupRequest("Workflow", null, null, null, "study", "1.0.0", parametersJson, NodeJobTarget.OwnNodes, null));
            Assert.Empty(await ChangesAsync(setupId_Workflow));
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact_ref SET expires_at = now() - interval '1 hour' WHERE owner_user_id = {nodeUser.UserId} AND sha256 = '{sha256}'");
            Assert.Equal([NodeRunSetupChange.InputFile], await ChangesAsync(setupId_Workflow));
            runCount = await RunCountAsync();
            await AssertStartsNothingAsync(RunWorkflowAsync(setupId_Workflow, "study", "1.0.0", parametersJson), NodeRunSetupChange.InputFile);
            Assert.Equal(runCount, await RunCountAsync());

            // A newer version of the workflow.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.artifact_ref SET expires_at = now() + interval '90 days' WHERE owner_user_id = {nodeUser.UserId} AND sha256 = '{sha256}'");
            NodeWorkflow nodeWorkflow = RouteWorkflow();
            WriteWorkflowDefinition("c.json", eCDsa, new NodeWorkflow("study", "2.0.0", nodeWorkflow.ParametersJson, nodeWorkflow.Steps, null));
            Assert.Equal([NodeRunSetupChange.NewVersion], await ChangesAsync(setupId_Workflow));
            await AssertStartsNothingAsync(RunWorkflowAsync(setupId_Workflow, "study", "2.0.0", parametersJson), NodeRunSetupChange.NewVersion);

            // The right to write shared data, gone or gained: only for a workflow that stores it.
            PackageManifest packageManifest_Solver = SolarSolverPackageManifest();
            byte[] content = Guid.NewGuid().ToByteArray();
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM node.package WHERE name = '{packageManifest_Solver.Name}'");
            Assert.Equal(DiGi.Node.PostgreSQL.Enums.NodeInsertOutcome.Inserted, await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(npgsqlConnection, Guid.NewGuid(), packageManifest_Solver, System.Convert.ToHexStringLower(SHA256.HashData(content)), [1], NodeSignatureAlgorithm.EcdsaP256Sha256, content, null, null, NodePackageCreator.Pipeline, null));
            NodeWorkflow nodeWorkflow_Solar = Assert.Single(Core.Convert.ToDiGi<NodeWorkflow>(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Definitions", "solar.buildingradiation.json")))!);
            WriteWorkflowDefinition("solar.json", eCDsa, nodeWorkflow_Solar);

            const string parametersJson_Solar = """{"countyIds":[1]}""";
            Guid setupId_Solar = await SaveAsync(new NodeRunSetupRequest("Solar", null, null, null, nodeWorkflow_Solar.Name, nodeWorkflow_Solar.Version, parametersJson_Solar, NodeJobTarget.OwnNodes, null));
            Assert.Empty(await ChangesAsync(setupId_Solar));
            nodeWebAPIHost.UserDirectory.UserIds_WithoutSharedData.Add(nodeUser.UserId);
            try
            {
                Assert.Equal([NodeRunSetupChange.SharedData], await ChangesAsync(setupId_Solar));
                Assert.DoesNotContain(NodeRunSetupChange.SharedData, await ChangesAsync(setupId_Workflow));
                runCount = await RunCountAsync();
                await AssertStartsNothingAsync(RunWorkflowAsync(setupId_Solar, nodeWorkflow_Solar.Name!, nodeWorkflow_Solar.Version!, parametersJson_Solar), NodeRunSetupChange.SharedData);
                Assert.Equal(runCount, await RunCountAsync());
            }
            finally
            {
                nodeWebAPIHost.UserDirectory.UserIds_WithoutSharedData.Clear();
            }

            // A script whose every version is disabled cannot run at all.
            await ExecuteAsync(npgsqlConnection, "UPDATE node.package SET disabled_at = now() WHERE name = 'DiffersFact'");
            Assert.Equal([NodeRunSetupChange.Unavailable], await ChangesAsync(setupId));
        }
    }
}
