using DiGi.Analytical.Building.Classes;
using DiGi.EPW.Classes;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Runtime.Classes;
using DiGi.Node.Runtime.Interfaces;
using DiGi.Node.Runtime.Testing.Classes;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a step can be driven with the test context of <c>DiGi.Node.Runtime.Testing</c> on the inputs of the solar pilot, <c>tile</c> and <c>weather</c>, both from the folder <c>files</c>: the result it adds is the one of the solve entry, and its map can be read (DiGi.Node#13).
        /// </summary>
        [MediumFact]
        public async Task NodeStepTestContext_Solve()
        {
            BuildingModel? buildingModel = Core.Convert.ToDiGi<BuildingModel>(await File.ReadAllTextAsync(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "BuildingModel_ValidGeometry.json")!))?.FirstOrDefault();
            Assert.NotNull(buildingModel);
            Assert.True(GIS.Analytical.Modify.UpdateBuildingInformation(buildingModel));
            Assert.True(buildingModel.SetValue(GIS.Analytical.Enums.BuildingModelParameter.Reference, "R0", new Core.Parameter.Classes.SetValueSettings(true, false)));

            EPWFile ePWFile = SolarFixture_EPWFile();
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(5, [new BuildingSolarRadiationTileBuilding("R0", buildingModel, 7, null)], [buildingModel]);

            NodeStepTestArtifact? nodeStepTestArtifact_Tile = Node.Runtime.Testing.Create.NodeStepTestArtifact([buildingSolarRadiationTile]);
            NodeStepTestArtifact? nodeStepTestArtifact_Weather = Node.Runtime.Testing.Create.NodeStepTestArtifact([(Core.Interfaces.ISerializableObject)ePWFile]);
            Assert.NotNull(nodeStepTestArtifact_Tile);
            Assert.NotNull(nodeStepTestArtifact_Weather);

            using NodeStepTestContext nodeStepTestContext = Node.Runtime.Testing.Create.NodeStepTestContext(
                inputs: new Dictionary<string, NodeStepTestInput>() { ["tile"] = new(nodeStepTestArtifact_Tile), ["weather"] = new(nodeStepTestArtifact_Weather) },
                packagePorts: [new PackagePort("results", NodeArtifactKind.Object, PackagePortCount.One, null, null), new PackagePort("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])]);

            NodeStepResult nodeStepResult = await new SolveNodeStep().ExecuteAsync(nodeStepTestContext);

            Assert.True(nodeStepResult.IsSucceeded);
            Assert.Equal(["results", "map"], nodeStepTestContext.Outputs.Select(x => x.Name));

            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = nodeStepTestContext.Outputs[0].SerializableObject as BuildingSolarRadiationTileResult;
            List<string> expected = SolarFixture_Strings(buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0] }));
            Assert.Single(expected);
            Assert.Equal(expected, SolarFixture_Strings(buildingSolarRadiationTileResult));

            NodeStepTestMapRow nodeStepTestMapRow = Assert.Single(Node.Runtime.Testing.Create.NodeStepTestMap(await File.ReadAllTextAsync(nodeStepTestContext.Outputs[1].Path!))!.Rows);
            Assert.Equal((5, "R0", 1.0), (nodeStepTestMapRow.CountyId, nodeStepTestMapRow.Reference, nodeStepTestMapRow.Values[0]));
        }

        /// <summary>
        /// A step as a package has one: it reads its two inputs, solves, and adds the result and a map.
        /// </summary>
        private sealed class SolveNodeStep : INodeStep
        {
            /// <inheritdoc/>
            public async Task<NodeStepResult> ExecuteAsync(INodeStepContext nodeStepContext)
            {
                BuildingSolarRadiationTile? buildingSolarRadiationTile = await nodeStepContext.Inputs["tile"].SingleAsync<BuildingSolarRadiationTile>(nodeStepContext.CancellationToken);
                EPWFile? ePWFile = await nodeStepContext.Inputs["weather"].SingleAsync<EPWFile>(nodeStepContext.CancellationToken);
                if (buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFile, new BuildingSolarRadiationSolveOptions() { Radii = [0] }) is not BuildingSolarRadiationTileResult buildingSolarRadiationTileResult)
                {
                    return NodeStepResult.Failed("Nothing was solved");
                }

                await nodeStepContext.AddOutputAsync("results", buildingSolarRadiationTileResult, nodeStepContext.CancellationToken);

                string text = string.Concat("countyId,reference,solved\n", string.Concat(buildingSolarRadiationTileResult.GetBuildingSolarRadiationResults(false)!.Select(x => string.Concat(x.CountyId, ",", x.Reference, ",1\n"))));
                await File.WriteAllTextAsync(Path.Combine(nodeStepContext.ScratchDirectory!, "map.csv"), text, nodeStepContext.CancellationToken);
                await nodeStepContext.AddOutputFileAsync("map", "map.csv", nodeStepContext.CancellationToken);
                return NodeStepResult.Succeeded();
            }
        }
    }
}
