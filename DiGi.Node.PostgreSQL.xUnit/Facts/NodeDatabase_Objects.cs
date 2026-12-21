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
        private const string packageExecutionInput = "{\"countyId\": 1465}";

        private static DiGi.Node.Classes.Node TestNode(NodeUser nodeUser, Guid? id = null, NodeSpecification? nodeSpecification = null, NodeBudget? nodeBudget = null, bool acceptSharedJobs = false)
        {
            return new DiGi.Node.Classes.Node(
                id ?? Guid.NewGuid(),
                nodeUser.UserId,
                nodeUser.Email,
                NodeKeyKind.Software,
                null,
                "FACT-MACHINE",
                null,
                "1.0.0",
                "1.0.0",
                1,
                nodeSpecification,
                null,
                nodeBudget,
                75,
                false,
                false,
                10,
                16384,
                1000,
                20,
                true,
                NodeState.Idle,
                NodeBusyReason.Undefined,
                acceptSharedJobs,
                false,
                null,
                null,
                DateTimeOffset.UnixEpoch,
                null);
        }

        private static NodeSpecification TestNodeSpecification()
        {
            return new NodeSpecification(
                new CpuSpecification("Test CPU", 16, 32, 3000),
                65536,
                [new GpuSpecification("Small", "Vendor", 2048, true), new GpuSpecification("Large", "Vendor", 8192, true), new GpuSpecification("Old", "Vendor", 16384, false)],
                100,
                "Windows 11",
                26100,
                null,
                "10.0",
                false,
                new BenchmarkSpecification(2000, 31200, 32, 1, DateTimeOffset.UnixEpoch));
        }

        private static PackageManifest TestPackageManifest(string name, PackageTrust packageTrust = PackageTrust.System, PackageKind packageKind = PackageKind.Step, MachineRequirement? machineRequirement = null, PackageExecution? packageExecution = null, int memoryMiB = 4096)
        {
            return new PackageManifest(
                name,
                "1.0.0",
                packageTrust,
                packageKind,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("a.dll", "A.Step"),
                ["gis.read"],
                NodeSandboxMode.Lpac,
                "{}",
                [new PackageFile("lib/a.dll", new string('a', 64), 1)],
                packageExecution ?? new PackageExecution(true, true, 5, false),
                new PackageRequirements(machineRequirement, null),
                new PackageResources(2, 0, 1),
                new PackageLimits(720, memoryMiB, null, 16));
        }

        private static async Task<Guid> InsertTestPackageAsync(NpgsqlConnection npgsqlConnection, PackageManifest? packageManifest = null, NodeUser? nodeUser = null)
        {
            Guid result = Guid.NewGuid();

            packageManifest ??= TestPackageManifest($"digi.fact.{result:N}", nodeUser is null ? PackageTrust.System : PackageTrust.User);

            NodeInsertOutcome nodeInsertOutcome = await npgsqlConnection.InsertNodePackageAsync(result, packageManifest, result.ToString("N"), new byte[64], NodeSignatureAlgorithm.EcdsaP256Sha256, [1, 2, 3], null, nodeUser, NodePackageCreator.Pipeline, null);
            Assert.Equal(NodeInsertOutcome.Inserted, nodeInsertOutcome);

            return result;
        }

        private static async Task<Guid> InsertTestNodeAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, NodeSpecification? nodeSpecification = null, NodeBudget? nodeBudget = null)
        {
            DiGi.Node.Classes.Node node = TestNode(nodeUser, nodeSpecification: nodeSpecification, nodeBudget: nodeBudget);

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node, node.Id.ToString("N")));
            if (nodeSpecification is not null)
            {
                Assert.True(await npgsqlConnection.UpdateNodeHeartbeatAsync(node));
            }

            return node.Id;
        }

        private static NodeJob TestNodeJob(NodeUser nodeUser, Guid packageId, Guid? nodeId = null, Guid? requestId = null, string inputJson = packageExecutionInput, int? memoryLimitMiB = null)
        {
            return new NodeJob(
                Guid.NewGuid(),
                nodeUser.UserId,
                nodeUser.Email,
                packageId,
                null,
                nodeId is null ? NodeJobTarget.OwnNodes : NodeJobTarget.Node,
                nodeId,
                requestId,
                null,
                null,
                inputJson,
                memoryLimitMiB,
                NodeJobStatus.Queued,
                NodeJobReason.Undefined,
                null,
                null,
                null,
                0,
                null,
                0,
                null,
                null,
                null,
                null,
                null,
                DateTimeOffset.UnixEpoch,
                null,
                null,
                false);
        }

        private static async Task<Guid> InsertTestNodeJobAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, Guid packageId, Guid? nodeId = null)
        {
            NodeJob nodeJob = TestNodeJob(nodeUser, packageId, nodeId);

            Assert.Equal(NodeInsertOutcome.Inserted, (await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.User, null, null)).Outcome);

            return nodeJob.Id;
        }

        private static async Task<string?> CountAsync(NpgsqlConnection npgsqlConnection, string tableName, string condition = "TRUE")
        {
            return await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {tableName} WHERE {condition}");
        }

        private static async Task<string?> EventCountAsync(NpgsqlConnection npgsqlConnection, NodeEventType nodeEventType)
        {
            return await CountAsync(npgsqlConnection, TableName.Event, $"type = {(int)nodeEventType}");
        }
    }
}
