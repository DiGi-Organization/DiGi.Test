using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the minimums against the shared case file. DiGi.Node#5 runs the same file through the SQL of the claim, so both must be changed together.
        /// </summary>
        [Fact]
        public void NodeFitResult_SharedCases()
        {
            JsonArray jsonArray = JsonNode.Parse(File.ReadAllText(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "Node_FitCases.json")!))!.AsArray();
            Assert.True(jsonArray.Count >= 30);
            Assert.Contains(jsonArray, x => x!["Fits"]!.GetValue<bool>());

            foreach (JsonNode? jsonNode in jsonArray)
            {
                JsonObject machine = jsonNode!["Machine"]!.AsObject();
                NodeSpecification nodeSpecification = new(
                    new CpuSpecification(null, null, (int?)machine["LogicalProcessors"], null),
                    (int?)machine["MemoryMiB"],
                    machine["Gpus"]?.AsArray().Select(x => new GpuSpecification(null, null, (int?)x!["DedicatedMemoryMiB"], (bool?)x["Direct3D12"])),
                    (int?)machine["FreeDiskGiB"],
                    null,
                    null,
                    null,
                    null,
                    null,
                    new BenchmarkSpecification(null, (int?)machine["BenchmarkMultiThread"], null, null, null));

                NodeFitResult nodeFitResult = nodeSpecification.NodeFitResult(new PackageRequirements(new MachineRequirement(jsonNode["Minimum"]!.DeepClone().AsObject()), null), (int)machine["MaxCpuPercent"]!, (bool?)machine["OnBattery"], (bool?)machine["RunOnBattery"]);

                string name = jsonNode["Name"]!.GetValue<string>();
                Assert.True((nodeFitResult.NodeFit == NodeFit.Fits) == jsonNode["Fits"]!.GetValue<bool>(), name);
                Assert.True(nodeFitResult.NodeFitItems!.Count == 0 == jsonNode["Fits"]!.GetValue<bool>(), name);
                Assert.True(nodeFitResult.NodeFitItems.All(x => x.IsMinimum && !string.IsNullOrWhiteSpace(x.Message)), name);
            }
        }

        /// <summary>
        /// Verifies a missing specification, missing requirements, and that a recommendation only lowers the verdict.
        /// </summary>
        [Fact]
        public void NodeFitResult_Recommended()
        {
            NodeSpecification nodeSpecification = new(new CpuSpecification(null, null, 8, null), 8192, null, 100, null, null, null, null, null, null);

            NodeFitResult nodeFitResult = ((NodeSpecification?)null).NodeFitResult(null, 75);
            Assert.Equal(NodeFit.DoesNotFit, nodeFitResult.NodeFit);
            Assert.Equal("Machine has not reported its specification yet", Assert.Single(nodeFitResult.NodeFitItems!).Message);

            Assert.Equal(NodeFit.Fits, nodeSpecification.NodeFitResult(null, 75).NodeFit);
            Assert.Equal(NodeFit.Fits, nodeSpecification.NodeFitResult(new PackageRequirements(null, null), 75).NodeFit);

            MachineRequirement recommended = new(16, 8192, null, null, null, null, 20000, false);
            nodeFitResult = nodeSpecification.NodeFitResult(new PackageRequirements(null, recommended), 75);
            Assert.Equal(NodeFit.BelowRecommended, nodeFitResult.NodeFit);
            NodeFitItem nodeFitItem = Assert.Single(nodeFitResult.NodeFitItems!);
            Assert.Equal((nameof(MachineRequirement.LogicalProcessors), false, 16L, 6L), (nodeFitItem.Requirement, nodeFitItem.IsMinimum, nodeFitItem.RequiredValue, nodeFitItem.ActualValue));
            Assert.Equal("Below recommended usable processor threads: 6 of 16", nodeFitItem.Message);

            Assert.Equal(2, nodeSpecification.NodeFitResult(new PackageRequirements(null, recommended), 75, downKbps: 19999).NodeFitItems!.Count);
            Assert.Single(nodeSpecification.NodeFitResult(new PackageRequirements(null, recommended), 75, downKbps: 20000).NodeFitItems!);

            // Below a minimum and a recommendation at once: the minimum decides and comes first.
            nodeFitResult = nodeSpecification.NodeFitResult(new PackageRequirements(new MachineRequirement(null, 8193, null, null, null, null, 99999, null), recommended), 75, downKbps: 1);
            Assert.Equal(NodeFit.DoesNotFit, nodeFitResult.NodeFit);
            Assert.Equal([true, false, false], nodeFitResult.NodeFitItems!.Select(x => x.IsMinimum));
        }

        /// <summary>
        /// Verifies the cap of the attempts for each trust level, and the defaults of missing resources.
        /// </summary>
        [Fact]
        public void MaxAttempts_And_Resources()
        {
            Assert.Equal(5, new PackageExecution(true, true, 9, false).MaxAttempts(PackageTrust.System));
            Assert.Equal(3, new PackageExecution(true, true, 9, false).MaxAttempts(PackageTrust.User));
            Assert.Equal(2, new PackageExecution(true, true, 2, false).MaxAttempts(PackageTrust.System));
            Assert.Equal(1, new PackageExecution(true, true, 0, false).MaxAttempts(PackageTrust.System));
            Assert.Equal(1, new PackageExecution(false, true, 9, false).MaxAttempts(PackageTrust.System));
            Assert.Equal(1, ((PackageExecution?)null).MaxAttempts(PackageTrust.User));
            Assert.Equal(0, new PackageExecution(true, true, 9, false).MaxAttempts(PackageTrust.Undefined));

            PackageResources packageResources = Create.PackageResources(null);
            Assert.Equal((1, 0, 1), (packageResources.MinThreads, packageResources.PreferredThreads, packageResources.Processes));
            packageResources = Create.PackageResources(new PackageResources(2, null, 8));
            Assert.Equal((2, 0, 8), (packageResources.MinThreads, packageResources.PreferredThreads, packageResources.Processes));
        }
    }
}
