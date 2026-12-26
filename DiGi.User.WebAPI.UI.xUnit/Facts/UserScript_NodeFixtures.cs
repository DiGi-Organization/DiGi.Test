using DiGi.Core.Interfaces;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the wire names <c>wwwroot/js/user.js</c> reads on the Nodes tab against the types DiGi.Node serializes, and writes the bodies the browser checks answer the relay routes with.
        /// <para>The bodies come from the real <c>DiGi.Node</c> classes, so a browser check can never pass on a member name or a number the service does not send. They are written to the reports directory, under <c>UserScript_NodeFixtures</c>.</para>
        /// </summary>
        [Fact]
        public void UserScript_NodeFixtures()
        {
            string? directory_Reports = Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly());
            Assert.NotNull(directory_Reports);

            string directory = Path.Combine(directory_Reports!, nameof(UserScript_NodeFixtures));
            Directory.CreateDirectory(directory);

            DateTimeOffset dateTimeOffset = DateTimeOffset.UtcNow;

            Guid guid_Node_Workstation = new("11111111-1111-4111-8111-111111111111");
            Guid guid_Node_Laptop = new("22222222-2222-4222-8222-222222222222");
            Guid guid_Package = new("33333333-3333-4333-8333-333333333333");
            Guid guid_Job_Running = new("44444444-4444-4444-8444-444444444444");
            Guid guid_Job_Failed = new("55555555-5555-4555-8555-555555555555");

            NodeSpecification nodeSpecification = new(
                new CpuSpecification("AMD Ryzen 9 7950X", 16, 32, 4500),
                65536,
                [new GpuSpecification("NVIDIA GeForce RTX 5090", "NVIDIA", 32768, true)],
                812,
                "Windows 11 Pro 24H2",
                26100,
                dateTimeOffset.AddDays(-3),
                ".NET 10.0.1",
                false,
                new BenchmarkSpecification(1480, 31200, 24, 1, dateTimeOffset.AddDays(-5)));

            NodeOverview nodeOverview_Workstation = new(
                NodeFixture(guid_Node_Workstation, "Studio workstation", "JAKUB-WS", nodeSpecification, 62, 48000, dateTimeOffset),
                NodeStatus.Available,
                NodeLoadLevel.Elevated,
                NodeAccessRole.Owner,
                true,
                2,
                18,
                29696);

            NodeOverview nodeOverview_Laptop = new(
                NodeFixture(guid_Node_Laptop, "Laptop", "JAKUB-XPS", nodeSpecification, 88, 12500, dateTimeOffset, dateTimeOffset.AddHours(-5)),
                NodeStatus.Busy,
                NodeLoadLevel.High,
                NodeAccessRole.Owner,
                false,
                1,
                12,
                8192);

            PackageManifest packageManifest = new(
                "Solar radiation",
                "1.0.0",
                PackageTrust.System,
                PackageKind.Task,
                1,
                "net10.0",
                null,
                null,
                null,
                NodeSandboxMode.Lpac,
                "{\"type\":\"object\",\"required\":[\"countyIds\"],\"properties\":{\"countyIds\":{\"type\":\"array\",\"items\":{\"type\":\"integer\"},\"format\":\"digi-county-id\"}}}",
                null,
                null,
                null,
                null,
                null);

            NodeFitResult nodeFitResult = new(NodeFit.BelowRecommended, [new NodeFitItem("MemoryMiB", false, 32768, 16384, "below recommended: 32 GB memory")]);

            NodeJob nodeJob_Running = NodeJobFixture(guid_Job_Running, guid_Package, guid_Node_Workstation, NodeJobStatus.Running, NodeJobReason.Undefined, 4210, 12000, dateTimeOffset);
            NodeJob nodeJob_Failed = NodeJobFixture(guid_Job_Failed, guid_Package, guid_Node_Laptop, NodeJobStatus.Failed, NodeJobReason.Crash, null, null, dateTimeOffset);

            List<NodeSettingResult> nodeSettingResults = [];
            foreach (string key in new[] { "nodes.maxPerAccount", "jobs.maxActive", "jobs.maxPerHour", "workflows.maxRunning", "artifacts.quotaGB", "jobs.waitingDays", "retention.jobDays", "retention.outputDays", "retention.eventDays", "notify.cannotStartMinutes" })
            {
                NodeSettingResult? nodeSettingResult = DiGi.Node.Query.NodeSettingResult(key, null, null, null);
                Assert.NotNull(nodeSettingResult);
                nodeSettingResults.Add(nodeSettingResult!);
            }

            WriteFixture(directory, "nodes", new NodeOverviewsResult([nodeOverview_Workstation, nodeOverview_Laptop]), "NodeOverviews", "Node", "Status", "LoadLevel", "IsDefault", "Role", "DisputedAt", "RunningJobCount", "ReservedThreads", "ReservedMemoryMiB", "DisplayName", "MachineName", "Specification", "Cpu", "PhysicalCores", "LogicalProcessors", "MemoryMiB", "Gpus", "DedicatedMemoryMiB", "FreeDiskGiB", "HasBattery", "Benchmark", "MultiThread", "CpuPercent", "DownKbps", "RttMs", "MaxCpuPercent", "Budget", "SandboxOk", "LastSeenAt");
            WriteFixture(directory, "packages", new NodePackagesResult([new NodePackage(guid_Package, new string('a', 64), packageManifest, dateTimeOffset, null)]), "NodePackages", "Id", "Manifest", "Name", "Version", "ParametersJson");
            WriteFixture(directory, "jobs", new NodeJobsResult([nodeJob_Running, nodeJob_Failed]), "NodeJobs", "PackageId", "NodeId", "ClaimedNodeId", "Status", "ProgressCurrent", "ProgressTotal", "ProgressMessage", "CreatedAt");
            WriteFixture(directory, "jobDetails", new NodeJobDetailsResult(nodeJob_Failed, ["Started.", "<img src=x onerror=alert(1)>"]), "NodeJob", "LogLines");
            WriteFixture(
                directory,
                "events",
                new NodeEventsResult(
                    [
                        new NodeEvent(new Guid("66666666-6666-4666-8666-666666666666"), NodeEventType.JobFailed, NodeEventSeverity.Warning, NodeEventActor.Node, guid_Node_Laptop, guid_Job_Failed, null, dateTimeOffset.AddMinutes(-2), null, null, "Solar radiation failed on Laptop."),
                        new NodeEvent(new Guid("77777777-7777-4777-8777-777777777777"), NodeEventType.JobCreated, NodeEventSeverity.Info, NodeEventActor.User, guid_Node_Workstation, guid_Job_Running, null, dateTimeOffset.AddMinutes(-9), dateTimeOffset, null, "You started Solar radiation.")
                    ],
                    "1"),
                "NodeEvents", "Type", "Actor", "NodeId", "JobId", "CreatedAt", "ReadAt", "Text");
            WriteFixture(directory, "summary", new NodeEventSummaryResult(1, false, true), "Unread", "Pinned", "Poll");
            WriteFixture(directory, "settings", new NodeSettingsResult(nodeSettingResults, [new NodeSettingUsage("nodes.maxPerAccount", 2), new NodeSettingUsage("jobs.maxActive", 1), new NodeSettingUsage("jobs.maxPerHour", 6)]), "NodeSettingResults", "NodeSettingUsages", "Key", "Value", "Allowed", "Minimum", "Maximum", "UserMinimum", "DefaultValue");
            WriteFixture(directory, "notifications", new NodeNotificationPreferenceSet([new NodeNotificationPreference(NodeEventCategory.Security, [NodeNotificationChannel.Bell, NodeNotificationChannel.Email])]), "NodeNotificationPreferences", "Category", "Channels");
            WriteFixture(directory, "packageFits", new NodePackageFitsResult([new NodePackageFit(guid_Package, "Solar radiation", "1.0.0", nodeFitResult)]), "NodePackageFits", "Fit", "NodeFit", "NodeFitItems", "Message");
            WriteFixture(directory, "machineFits", new NodeMachineFitsResult([new NodeMachineFit(guid_Node_Workstation, "Studio workstation", NodeStatus.Available, nodeFitResult)]), "NodeMachineFits", "NodeId", "Name", "Status", "Fit");
            WriteFixture(directory, "pairing", new NodePairingLookupResult("JAKUB-WS", "Windows 11", "PL"), "MachineName", "OsVersion", "Country");
            WriteWorkflowFixtures(directory, guid_Node_Workstation, dateTimeOffset);
            WriteMapFixtures(directory, dateTimeOffset);
            WriteFixture(directory, "release", new NodeRelease("0.1.3", dateTimeOffset.AddDays(-5), 59768832, new string('b', 64), "DiGi.Node-win-Setup.exe"), "Version", "ReleasedAt", "Size", "Sha256", "FileName");
        }

        private static void WriteWorkflowFixtures(string directory, Guid nodeId, DateTimeOffset dateTimeOffset)
        {
            const string parametersJson = "{\"type\":\"object\",\"required\":[\"countyIds\"],\"properties\":{\"countyIds\":{\"type\":\"array\",\"items\":{\"type\":\"integer\"},\"format\":\"digi-county-id\"}}}";

            NodeWorkflow nodeWorkflow = new("Solar radiation", "1.0.0", parametersJson, [new NodeWorkflowStep("tiles", "gis.buildingtiles", "1.0.0", null, null, null, false)], null);

            NodeWorkflowResult nodeWorkflowResult_Running = new(new Guid("88888888-8888-4888-8888-888888888888"), "Solar radiation", "1.0.0", NodeWorkflowStatus.Running, NodeJobReason.Undefined, NodeJobTarget.OwnNodes, null, 4, 1, 0, dateTimeOffset.AddMinutes(-3), null);
            NodeWorkflowResult nodeWorkflowResult_Ended = new(new Guid("99999999-9999-4999-8999-999999999999"), "Solar radiation", "1.0.0", NodeWorkflowStatus.Succeeded, NodeJobReason.Undefined, NodeJobTarget.Node, nodeId, 4, 4, 2, dateTimeOffset.AddHours(-2), dateTimeOffset.AddHours(-1));

            NodeWorkflowStepResult nodeWorkflowStepResult = new("solve", "solar.radiation", "1.0.0", NodeWorkflowStepStatus.Succeeded, 120, 0, 0, 118, 2, 40, dateTimeOffset.AddDays(-2), [new NodeWorkflowFailureResult(Guid.NewGuid(), 6, 1, NodeJobReason.Crash, "Out of range.")], new NodeServerStepReport(5400, 3, "SharedDataWriter"));
            NodeWorkflowOutputResult nodeWorkflowOutputResult = new("store", "results", new string('c', 64), "County 1201.json", "application/json", false, dateTimeOffset.AddDays(80));

            WriteFixture(directory, "workflowDefinitions", new NodeWorkflowDefinitionsResult([nodeWorkflow]), "NodeWorkflows", "Name", "Version", "ParametersJson", "Steps", "PackageName");
            WriteFixture(directory, "workflows", new NodeWorkflowsResult([nodeWorkflowResult_Running, nodeWorkflowResult_Ended]), "NodeWorkflows", "Id", "Name", "Version", "Status", "Reason", "Target", "NodeId", "StepCount", "EndedStepCount", "FailedCount", "CreatedAt", "FinishedAt");
            WriteFixture(directory, "workflowDetails", new NodeWorkflowDetailsResult(nodeWorkflowResult_Ended, "{\"countyIds\":[1]}", [nodeWorkflowStepResult], [nodeWorkflowOutputResult]), "ParametersJson", "Steps", "StepId", "PackageName", "Status", "TotalCount", "WaitingCount", "RunningCount", "SucceededCount", "FailedCount", "ReusedCount", "ReusedFrom", "Failures", "ElementIndex", "ElementCount", "Reason", "Message", "Report", "StoredCount", "RefusedCount", "KeptPrivateReason", "Outputs", "Name", "Sha256", "FileName", "Pinned", "ExpiresAt");
        }

        private static DiGi.Node.Classes.Node NodeFixture(Guid id, string displayName, string machineName, NodeSpecification nodeSpecification, int cpuPercent, int downKbps, DateTimeOffset dateTimeOffset, DateTimeOffset? disputedAt = null)
        {
            return new DiGi.Node.Classes.Node(
                id,
                1,
                "anna@example.test",
                NodeKeyKind.Tpm,
                dateTimeOffset.AddDays(-6),
                machineName,
                displayName,
                "0.1.3",
                "0.1.3",
                1,
                nodeSpecification,
                dateTimeOffset.AddMinutes(-1),
                new NodeBudget(24, 39321, 50, 2),
                75,
                false,
                false,
                cpuPercent,
                30000,
                downKbps,
                31,
                true,
                NodeState.Busy,
                NodeBusyReason.BudgetFull,
                false,
                true,
                dateTimeOffset.AddSeconds(-4),
                disputedAt,
                dateTimeOffset.AddDays(-6),
                null);
        }

        private static NodeJob NodeJobFixture(Guid id, Guid packageId, Guid nodeId, NodeJobStatus nodeJobStatus, NodeJobReason nodeJobReason, long? progressCurrent, long? progressTotal, DateTimeOffset dateTimeOffset)
        {
            return new NodeJob(
                id,
                1,
                "anna@example.test",
                packageId,
                null,
                NodeJobTarget.Node,
                nodeId,
                null,
                nodeId,
                null,
                "{\"countyIds\":[1]}",
                null,
                nodeJobStatus,
                nodeJobReason,
                progressCurrent,
                progressTotal,
                progressCurrent is null ? null : "County 1201",
                1,
                null,
                0,
                null,
                null,
                null,
                dateTimeOffset.AddMinutes(-8),
                null,
                dateTimeOffset.AddMinutes(-9),
                dateTimeOffset.AddMinutes(-8),
                nodeJobStatus == NodeJobStatus.Failed ? dateTimeOffset.AddMinutes(-2) : null,
                false);
        }

        // What the results map of DiGi.GIS.WebAPI.UI (results-map.js) and "Show on map" of user.js read.
        private static void WriteMapFixtures(string directory, DateTimeOffset dateTimeOffset)
        {
            const string schema = "{\"type\":\"object\",\"required\":[\"countyIds\"],\"properties\":{\"countyIds\":{\"type\":\"array\",\"items\":{\"type\":\"integer\"},\"format\":\"digi-county-id\"},\"radii\":{\"type\":\"array\",\"items\":{\"type\":\"integer\"}},\"selection\":{\"type\":\"integer\",\"enum\":[1,2,3],\"default\":1},\"includeUnknownAge\":{\"type\":\"boolean\"}}}";
            const string parametersJson = "{\"countyIds\":[1465],\"radii\":[0,50,100],\"selection\":1}";

            Guid guid_Workflow = new("aaaaaaaa-1111-4111-8111-111111111111");

            NodeWorkflow nodeWorkflow = new("Solar radiation", "1.0.0", schema, [new NodeWorkflowStep("tiles", DiGi.Node.Constants.ServerStep.GISBuildingTiles, "1.0.0", null, null, null, false)], null);
            NodeWorkflowResult nodeWorkflowResult = new(guid_Workflow, "Solar radiation", "1.0.0", NodeWorkflowStatus.Running, NodeJobReason.Undefined, NodeJobTarget.OwnNodes, null, 2, 1, 0, dateTimeOffset.AddMinutes(-30), null);

            NodeMapRow[] nodeMapRows = [new NodeMapRow(1465, "A", 812.5), new NodeMapRow(1465, "<b>B</b>", null)];
            NodeMapResult nodeMapResult = new(
                [new PackageMapValue("annual", "Annual radiation <img src=x onerror=alert(1)>", "kWh/m2", PackageMapScale.Sequential), new PackageMapValue("change", "Change", "%", PackageMapScale.Diverging)],
                "annual",
                NodeMapCheck.NotChecked,
                [new NodeMapTile(new Guid("bbbbbbbb-1111-4111-8111-111111111111"), NodeJobStatus.Succeeded, nodeMapRows)],
                1,
                false);

            WriteFixture(directory, "mapWorkflowDefinitions", new NodeWorkflowDefinitionsResult([nodeWorkflow]), "NodeWorkflows", "Name", "Version", "ParametersJson", "Steps", "PackageName");
            WriteFixture(directory, "mapWorkflows", new NodeWorkflowsResult([nodeWorkflowResult]), "NodeWorkflows", "Id", "Name", "Version", "Status", "Target", "CreatedAt");
            WriteFixture(directory, "mapWorkflowDetails", new NodeWorkflowDetailsResult(nodeWorkflowResult, parametersJson, [], []), "NodeWorkflow", "ParametersJson", "Steps");
            WriteFixture(directory, "map", nodeMapResult, "Values", "Column", "Label", "Unit", "Scale", "Value", "Check", "Tiles", "JobId", "Status", "Rows", "CountyId", "Reference", "After", "HasMore");
            WriteFixture(directory, "overview", new NodeResultOverview(1465, 8790, 312, 298, 4, dateTimeOffset, false), "CountyId", "UpToDateCount", "ChangedCount", "MissingCount", "UnknownAgeCount", "ComputedAt", "IsSharedDataWriter");
        }

        private static void WriteFixture(string directory, string name, ISerializableObject serializableObject, params string[] memberNames)
        {
            string? json = Core.Convert.ToSystem_String(serializableObject);
            Assert.False(string.IsNullOrWhiteSpace(json));

            foreach (string memberName in memberNames)
            {
                Assert.True(json!.Contains($"\"{memberName}\":", StringComparison.Ordinal), $"{name}: user.js reads {memberName}, which the body does not hold.");
            }

            File.WriteAllText(Path.Combine(directory, name + ".json"), json);
        }
    }
}
