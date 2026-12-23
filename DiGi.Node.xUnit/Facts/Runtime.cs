using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Runtime.Classes;
using DiGi.Node.Runtime.Interfaces;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the runtime assembly depends on nothing but the base library: a package loads it, so a dependency would pin the version for every package.
        /// </summary>
        [Fact]
        public void Runtime_OnlyBaseLibrary()
        {
            Assert.Equal(["netstandard"], typeof(INodeJobContext).Assembly.GetReferencedAssemblies().Select(x => x.Name));
            Assert.Equal(typeof(string), typeof(INodeJobContext).GetProperty(nameof(INodeJobContext.CheckpointJson))!.PropertyType);
            Assert.Equal(typeof(Task<bool>), typeof(INodeJobContext).GetMethod(nameof(INodeJobContext.SaveCheckpointAsync), [typeof(string), typeof(CancellationToken)])!.ReturnType);
            Assert.Equal(typeof(Task<string>), typeof(INodeTask).GetMethod(nameof(INodeTask.ExecuteAsync), [typeof(INodeJobContext)])!.ReturnType);
        }

        /// <summary>
        /// Verifies the step API packages compile against: it names no type of DiGi.Core, gives a step no network, and its result says one of two things.
        /// </summary>
        [Fact]
        public void Runtime_StepApi()
        {
            Assert.Equal(typeof(Task<NodeStepResult>), typeof(INodeStep).GetMethod(nameof(INodeStep.ExecuteAsync), [typeof(INodeStepContext)])!.ReturnType);
            Assert.Equal(typeof(Task), typeof(INodeStepContext).GetMethod(nameof(INodeStepContext.AddOutputAsync), [typeof(string), typeof(object), typeof(CancellationToken)])!.ReturnType);
            Assert.DoesNotContain(typeof(INodeStepContext).GetProperties(), x => x.PropertyType.FullName!.StartsWith("System.Net", System.StringComparison.Ordinal));

            NodeStepResult nodeStepResult = NodeStepResult.Succeeded("{}");
            Assert.Equal((true, "{}", null), (nodeStepResult.IsSucceeded, nodeStepResult.SummaryJson, nodeStepResult.Message));

            nodeStepResult = NodeStepResult.Failed("Missing input");
            Assert.Equal((false, null, "Missing input"), (nodeStepResult.IsSucceeded, nodeStepResult.SummaryJson, nodeStepResult.Message));
        }

        /// <summary>
        /// Verifies the ceiling of each trust level, and that everything unknown is refused.
        /// </summary>
        /// <param name="capability">The capability.</param>
        /// <param name="system">The expected answer for a system package.</param>
        /// <param name="user">The expected answer for a user package.</param>
        [Theory]
        [InlineData("gis.read", true, true)]
        [InlineData("files.read.user-picked", true, true)]
        [InlineData("gpu", true, false)]
        [InlineData("process.spawn", true, false)]
        [InlineData("network.any", false, false)]
        [InlineData("gis.write.solar", false, false)]
        [InlineData("GIS.READ", false, false)]
        [InlineData("gis.read ", false, false)]
        [InlineData("", false, false)]
        [InlineData(null, false, false)]
        public void IsCapabilityAllowed_Ceiling(string? capability, bool system, bool user)
        {
            Assert.Equal(system, Query.IsCapabilityAllowed(capability, PackageTrust.System));
            Assert.Equal(user, Query.IsCapabilityAllowed(capability, PackageTrust.User));
            Assert.False(Query.IsCapabilityAllowed(capability, PackageTrust.Undefined));
        }

        /// <summary>
        /// Verifies that the route table holds only exact reading routes of known capabilities. Whether they exist on the server is checked in DiGi.GIS.WebAPI.xUnit.
        /// </summary>
        [Fact]
        public void CapabilityRoutes_ReadOnly()
        {
            List<CapabilityRoute> capabilityRoutes = Create.CapabilityRoutes();

            Assert.NotEmpty(capabilityRoutes);
            Assert.Equal(capabilityRoutes.Count, capabilityRoutes.Select(x => x.RouteTemplate).Distinct().Count());
            Assert.All(capabilityRoutes, x =>
            {
                Assert.Equal((Constants.Capability.GisRead, "GET", false), (x.Capability, x.HttpMethod, x.IsIdempotentWrite));
                Assert.Matches("^gis/[a-z0-9]+/[a-z0-9]+$", x.RouteTemplate);
                Assert.NotEmpty(x.QueryNames!);
            });
        }
    }
}
