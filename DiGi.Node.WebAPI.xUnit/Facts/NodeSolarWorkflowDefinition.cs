using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.GIS.PostgreSQL.Solar.Enums;
using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Enums;
using DiGi.Node.WebAPI.Classes;
using Microsoft.Extensions.DependencyInjection;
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
        /// Proves the committed solar system workflow (DiGi.Node, <c>files/workflows</c>) against the running service: signed with a release key it is offered, its steps fit the server's steps and the solar package, and what a start sends is read by every step (DiGi.Node#15).
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSolarWorkflowDefinition()
        {
            string text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Definitions", "solar.buildingradiation.json"));
            NodeWorkflow nodeWorkflow = Assert.Single(Core.Convert.ToDiGi<NodeWorkflow>(text)!);

            PackageManifest packageManifest_Solver = SolarSolverPackageManifest();

            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            if (Directory.Exists(workflowsDirectory))
            {
                Directory.Delete(workflowsDirectory, true);
            }

            Directory.CreateDirectory(workflowsDirectory);
            WriteWorkflowDefinition("solar.json", eCDsa, nodeWorkflow);

            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(false, null, [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))]));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            byte[] content = Guid.NewGuid().ToByteArray();
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM node.package WHERE name = '{packageManifest_Solver.Name}'");
            Assert.Equal(NodeInsertOutcome.Inserted, await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(npgsqlConnection, Guid.NewGuid(), packageManifest_Solver, System.Convert.ToHexStringLower(SHA256.HashData(content)), [1], NodeSignatureAlgorithm.EcdsaP256Sha256, content, null, null, NodePackageCreator.Pipeline, null));

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/workflows/definitions", SessionOf(nodeWebAPIHost, nodeUser)))
            {
                NodeWorkflowDefinitionsResult nodeWorkflowDefinitionsResult = await ReadAsync<NodeWorkflowDefinitionsResult>(httpResponseMessage);
                NodeWorkflow nodeWorkflow_Offered = Assert.Single(nodeWorkflowDefinitionsResult.NodeWorkflows!);

                // It maps over the tiles of a server source, so it has a trial of three of them.
                Assert.Equal(["solar.buildingradiation@1.0.0"], nodeWorkflowDefinitionsResult.TrialWorkflows!);
                Assert.Equal(3, nodeWorkflowDefinitionsResult.TrialElementCount);
                Assert.Equal(("solar.buildingradiation", "1.0.0", nodeWorkflow.ParametersJson), (nodeWorkflow_Offered.Name, nodeWorkflow_Offered.Version, nodeWorkflow_Offered.ParametersJson));
            }

            Assert.Equal((10, "solve"), (Assert.Single(nodeWorkflow.FailurePolicies!).MaxFailedPercent!.Value, nodeWorkflow.FailurePolicies![0].StepId));

            Dictionary<string, PackageManifest> packageManifests_Server = nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>().NodeServerSteps.ToDictionary(x => x.PackageManifest.Name!, x => x.PackageManifest);
            Dictionary<string, PackageManifest> packageManifests = nodeWorkflow.Steps!.ToDictionary(x => x.Id!, x => x.PackageName == packageManifest_Solver.Name ? packageManifest_Solver : packageManifests_Server[x.PackageName!]);

            // What the run form sends: only the counties, every field filled in, and a value the schema refuses.
            foreach ((string parametersJson, int[] radii, BuildingSelection selection, bool includeUnknownAge, int? buildingCountMax) in new (string, int[], BuildingSelection, bool, int?)[]
            {
                ("{\"countyIds\":[5]}", [0, 50, 100], BuildingSelection.Missing, false, null),
                ("{\"countyIds\":[5,7],\"radii\":[0,50],\"selection\":2,\"includeUnknownAge\":true,\"buildingCountMax\":3}", [0, 50], BuildingSelection.MissingOrChanged, true, 3)
            })
            {
                Assert.Empty(DiGi.Node.Query.ParameterErrors(parametersJson, nodeWorkflow.ParametersJson));
                Assert.Empty(DiGi.Node.PostgreSQL.Query.NodeWorkflowInputErrors(nodeWorkflow, packageManifests, parametersJson, null));

                foreach (NodeWorkflowStep nodeWorkflowStep in nodeWorkflow.Steps!.Where(x => x.Id != "store"))
                {
                    string parametersJson_Step = DiGi.Node.Query.NodeWorkflowStepParametersJson(nodeWorkflowStep.ParametersJson, parametersJson)!;
                    if (nodeWorkflowStep.Id == "solve")
                    {
                        // What the server's check of a sample reads. The cap of a trial run is not among it: the reading step applies it.
                        BuildingSolarRadiationSolveOptions? buildingSolarRadiationSolveOptions = Create.NodeSolarSolveOptions(parametersJson_Step);
                        Assert.NotNull(buildingSolarRadiationSolveOptions);
                        Assert.Equal(radii.Select(x => (double)x), buildingSolarRadiationSolveOptions.Radii!.Select(x => (double)x));
                        continue;
                    }

                    NodeBuildingTilesParameters? nodeBuildingTilesParameters = Create.NodeBuildingTilesParameters(parametersJson_Step);
                    Assert.NotNull(nodeBuildingTilesParameters);
                    Assert.Equal(radii.Select(x => (double)x), nodeBuildingTilesParameters.Radii.Select(x => (double)x));
                    Assert.Equal((selection, includeUnknownAge, buildingCountMax), (nodeBuildingTilesParameters.Selection, nodeBuildingTilesParameters.IncludeUnknownAge, nodeBuildingTilesParameters.BuildingCountMax));
                }
            }

            Assert.NotEmpty(DiGi.Node.Query.ParameterErrors("{\"countyIds\":[5],\"tileSize\":100}", nodeWorkflow.ParametersJson));
            Assert.NotEmpty(DiGi.Node.Query.ParameterErrors("{}", nodeWorkflow.ParametersJson));
            Assert.NotEmpty(DiGi.Node.Query.ParameterErrors("{\"countyIds\":[5],\"selection\":0}", nodeWorkflow.ParametersJson));
            Assert.NotEmpty(DiGi.Node.Query.ParameterErrors("{\"countyIds\":[5],\"skipExisting\":true}", nodeWorkflow.ParametersJson));
        }

        /// <summary>
        /// Proves the answer Run to a solar run that an access token asked for (19 §4): the run may write shared data when the account may, although the storing step runs on the server and has no stored script, and may not when the account may not or the permissions of the token deny it.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSolarWorkflow_ApprovedForModel_SharedData()
        {
            NodeWorkflow nodeWorkflow = Assert.Single(Core.Convert.ToDiGi<NodeWorkflow>(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Definitions", "solar.buildingradiation.json")))!);
            PackageManifest packageManifest_Solver = SolarSolverPackageManifest();
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            if (Directory.Exists(workflowsDirectory))
            {
                Directory.Delete(workflowsDirectory, true);
            }

            Directory.CreateDirectory(workflowsDirectory);
            WriteWorkflowDefinition("solar.json", eCDsa, nodeWorkflow);

            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(false, null, [new PackageKey("release", System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()))]));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            byte[] content = Guid.NewGuid().ToByteArray();
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM node.package WHERE name = '{packageManifest_Solver.Name}'");
            Assert.Equal(NodeInsertOutcome.Inserted, await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(npgsqlConnection, Guid.NewGuid(), packageManifest_Solver, System.Convert.ToHexStringLower(SHA256.HashData(content)), [1], NodeSignatureAlgorithm.EcdsaP256Sha256, content, null, null, NodePackageCreator.Pipeline, null));

            // By default a model may not change shared data (19 §2), so the approved run keeps its results private.
            foreach ((bool isSharedDataWriter, bool isAsk) in new[] { (true, true), (false, true), (true, false) })
            {
                NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
                if (!isSharedDataWriter)
                {
                    nodeWebAPIHost.UserDirectory.UserIds_WithoutSharedData.Add(nodeUser.UserId);
                }

                await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
                (string token, Guid accessTokenId) = NodeRunTokenOf(nodeWebAPIHost, nodeUser);
                if (isAsk)
                {
                    NodePermissionSettings nodePermissionSettings = new(NodePermissionMode.Custom, [new NodePermissionChoice(NodePermissionAction.RunOnOwnMachines, NodePermission.Ask), new NodePermissionChoice(NodePermissionAction.ChangeSharedData, NodePermission.Ask)], null, null);
                    using HttpResponseMessage httpResponseMessage_Permissions = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/ai/permissions", SessionOf(nodeWebAPIHost, nodeUser), new NodeAiPermissionRequest(NodePermissionSubject.AccessToken, accessTokenId, nodePermissionSettings, false));
                    Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Permissions.StatusCode);
                }

                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/workflows", token, new NodeWorkflowCreateRequest(nodeWorkflow.Name, nodeWorkflow.Version, "{\"countyIds\":[5]}", NodeJobTarget.OwnNodes, null, Guid.NewGuid()));
                NodeWorkflowStateResult nodeWorkflowStateResult = await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage, HttpStatusCode.Accepted);
                Assert.Equal(NodeWorkflowStatus.AwaitingApproval, nodeWorkflowStateResult.Status);

                using HttpResponseMessage httpResponseMessage_Approve = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/workflows/{nodeWorkflowStateResult.Id}/approve", SessionOf(nodeWebAPIHost, nodeUser));
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Approve.StatusCode);
                Assert.Equal(isSharedDataWriter && isAsk, await nodeWebAPIHost.Converter.IsNodeWorkflowSharedDataAllowedAsync(nodeWorkflowStateResult.Id));
            }
        }

        // The ports and the parameters of digi.solar.buildingradiation 0.1.0, as in NodePackage.json of DiGi.Node.Packages.Solar.
        private static PackageManifest SolarSolverPackageManifest()
        {
            const string parametersJson_Solver = """
                {"type":"object","required":["countyIds"],"additionalProperties":false,"properties":{
                "countyIds":{"type":"array","items":{"type":"integer","format":"digi-county-id"},"minItems":1,"maxItems":50},
                "radii":{"type":"array","items":{"type":"integer","minimum":0,"maximum":500},"minItems":1,"default":[0,50,100]},
                "skipExisting":{"type":"boolean","default":true},
                "buildingCountMax":{"type":["integer","null"],"minimum":1,"default":null},
                "tileSize":{"type":"integer","minimum":50,"maximum":1000,"default":250},
                "buildingBatchSize":{"type":"integer","minimum":10,"maximum":1000,"default":100},
                "receiverCountMax":{"type":"integer","default":400},
                "casterTriangleCountMax":{"type":"integer","default":32000},
                "maxDegreeOfParallelism":{"type":"integer","minimum":0,"default":0}}}
                """;
            return new PackageManifest("digi.solar.buildingradiation", "0.1.0", PackageTrust.System, PackageKind.Step, 1, null, null, null, null, NodeSandboxMode.Undefined, parametersJson_Solver, null, null, null, null, new PackageLimits(null, 256, null, null), solverVersion: 1,
                packagePorts_Input: [new PackagePort("tile", NodeArtifactKind.Object, PackagePortCount.One, [typeof(BuildingSolarRadiationTile).FullName!], null), new PackagePort("weather", NodeArtifactKind.Object, PackagePortCount.One, [typeof(DiGi.EPW.Classes.EPWFile).FullName!], null)],
                packagePorts_Output: [new PackagePort("results", NodeArtifactKind.Object, PackagePortCount.One, [typeof(BuildingSolarRadiationTileResult).FullName!], null), new PackagePort("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])]);
        }
    }
}
