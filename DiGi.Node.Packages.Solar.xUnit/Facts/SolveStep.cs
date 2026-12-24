using DiGi.Analytical.Building.Classes;
using DiGi.Core.Interfaces;
using DiGi.GIS.PostgreSQL.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Packages.Solar.Classes;
using DiGi.Node.Runtime.Classes;
using DiGi.Node.Runtime.Testing.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.Packages.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the step on a real building and the Warsaw weather: its result is the one of the solve entry, the map holds the building, and the summary has its counts (DiGi.Node#14).
        /// </summary>
        [MediumFact]
        public async Task SolveStep_Solves()
        {
            BuildingSolarRadiationTile buildingSolarRadiationTile = Create.BuildingSolarRadiationTile();
            using NodeStepTestContext nodeStepTestContext = StepContext(buildingSolarRadiationTile, "{\"countyIds\":[5],\"radii\":[0]}");

            NodeStepResult nodeStepResult = await new SolveStep().ExecuteAsync(nodeStepTestContext);

            Assert.True(nodeStepResult.IsSucceeded, nodeStepResult.Message);
            Assert.Equal(["results", "map"], nodeStepTestContext.Outputs.Select(x => x.Name));

            BuildingSolarRadiationTileResult buildingSolarRadiationTileResult = Assert.IsType<BuildingSolarRadiationTileResult>(nodeStepTestContext.Outputs[0].SerializableObject);
            BuildingSolarRadiationTileResult? expected = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(Create.EPWFile(), new BuildingSolarRadiationSolveOptions() { Radii = [0] });
            Assert.Equal(1, buildingSolarRadiationTileResult.SolvedCount);
            Assert.Equal(expected.MapText(), buildingSolarRadiationTileResult.MapText());

            NodeStepTestMapRow nodeStepTestMapRow = Assert.Single(Node.Runtime.Testing.Create.NodeStepTestMap(await File.ReadAllTextAsync(nodeStepTestContext.Outputs[1].Path!))!.Rows);
            Assert.Equal((5, "R0"), (nodeStepTestMapRow.CountyId, nodeStepTestMapRow.Reference));
            Assert.InRange(nodeStepTestMapRow.Values[0], 200, 1500);

            JsonObject jsonObject = JsonNode.Parse(nodeStepResult.SummaryJson!)!.AsObject();
            Assert.Equal(["solved", "skipped", "failed", "failedSamples", "durationSeconds"], jsonObject.Select(x => x.Key));
            Assert.Equal((1, 0, 0), ((int)jsonObject["solved"]!, (int)jsonObject["skipped"]!, (int)jsonObject["failed"]!));
            Assert.Equal([(0L, (long?)1L, "Tile 1/1, batch 1/1"), (1L, 1L, "Tile 1/1, batch 1/1")], nodeStepTestContext.Reports.Select(x => (x.Current, x.Total, x.Message)));
        }

        /// <summary>
        /// Verifies the progress over several batches, that a building already solved is skipped, and that one that cannot be solved is counted and stops nothing.
        /// </summary>
        [Fact]
        public async Task SolveStep_Progress()
        {
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(5, Enumerable.Range(0, 26).Select(x => new BuildingSolarRadiationTileBuilding($"R{x}", new BuildingModel(), 7, x == 0 ? [0] : null)), null);
            using NodeStepTestContext nodeStepTestContext = StepContext(buildingSolarRadiationTile, "{\"countyIds\":[5],\"radii\":[0],\"buildingBatchSize\":10}");

            NodeStepResult nodeStepResult = await new SolveStep().ExecuteAsync(nodeStepTestContext);

            Assert.True(nodeStepResult.IsSucceeded, nodeStepResult.Message);
            JsonObject jsonObject = JsonNode.Parse(nodeStepResult.SummaryJson!)!.AsObject();
            Assert.Equal((0, 1, 25), ((int)jsonObject["solved"]!, (int)jsonObject["skipped"]!, (int)jsonObject["failed"]!));
            Assert.Equal([(1L, (long?)26L, "Tile 1/1, batch 1/3"), (11L, 26L, "Tile 1/1, batch 2/3"), (21L, 26L, "Tile 1/1, batch 3/3"), (26L, 26L, "Tile 1/1, batch 3/3")], nodeStepTestContext.Reports.Select(x => (x.Current, x.Total, x.Message)));
            Assert.Equal("countyId,reference,annualIrradiation\n", await File.ReadAllTextAsync(nodeStepTestContext.Outputs[1].Path!));
        }

        /// <summary>
        /// Verifies that wrong parameters or a missing input fail the step with a message and without an output, and that a cancelled job ends as cancelled.
        /// </summary>
        [Fact]
        public async Task SolveStep_Refuses()
        {
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(5, [new BuildingSolarRadiationTileBuilding("R0", new BuildingModel(), 7, null)], null);
            const string json = "{\"countyIds\":[5]}";
            foreach ((BuildingSolarRadiationTile? tile, bool hasWeather, string parametersJson, string message) in new (BuildingSolarRadiationTile?, bool, string, string)[] { (buildingSolarRadiationTile, true, "{}", "parameters"), (null, true, json, "tile"), (buildingSolarRadiationTile, false, json, "weather") })
            {
                using NodeStepTestContext nodeStepTestContext = StepContext(tile, parametersJson, hasWeather);
                NodeStepResult nodeStepResult = await new SolveStep().ExecuteAsync(nodeStepTestContext);
                Assert.False(nodeStepResult.IsSucceeded);
                Assert.Contains(message, nodeStepResult.Message, StringComparison.Ordinal);
                Assert.Empty(nodeStepTestContext.Outputs);
            }

            using NodeStepTestContext nodeStepTestContext_Canceled = StepContext(buildingSolarRadiationTile, json, cancellationToken: new CancellationToken(true));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SolveStep().ExecuteAsync(nodeStepTestContext_Canceled));
        }

        private static NodeStepTestContext StepContext(BuildingSolarRadiationTile? buildingSolarRadiationTile, string parametersJson, bool hasWeather = true, CancellationToken cancellationToken = default)
        {
            Dictionary<string, NodeStepTestInput> inputs = [];
            if (buildingSolarRadiationTile is not null)
            {
                inputs["tile"] = new NodeStepTestInput(Node.Runtime.Testing.Create.NodeStepTestArtifact([buildingSolarRadiationTile])!);
            }

            if (hasWeather)
            {
                inputs["weather"] = new NodeStepTestInput(Node.Runtime.Testing.Create.NodeStepTestArtifact([(ISerializableObject)Create.EPWFile()])!);
            }

            return Node.Runtime.Testing.Create.NodeStepTestContext(
                parametersJson,
                inputs,
                [new PackagePort("results", NodeArtifactKind.Object, PackagePortCount.One, null, null), new PackagePort("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])],
                cancellationToken: cancellationToken);
        }
    }
}
