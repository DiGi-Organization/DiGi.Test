using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the table of 25 §6: each line on its own, all of them together in order, and nothing where nothing differs.
        /// </summary>
        [Fact]
        public void NodeRunSetupDifferences()
        {
            NodeRunSetup nodeRunSetup = new(Guid.NewGuid(), "setup", "script", null, PackageTrust.System, "1.0.0", """{"a":1}""", NodeJobTarget.OwnNodes, null, true, null, null, default, default);
            const string parametersSchemaJson = """{"type":"object","properties":{"a":{"type":"integer"}},"required":["a"]}""";

            static List<NodeRunSetupChange> Changes(List<NodeRunSetupDifference>? nodeRunSetupDifferences)
            {
                Assert.NotNull(nodeRunSetupDifferences);
                return [.. nodeRunSetupDifferences.Select(x => x.Change)];
            }

            Assert.Empty(Changes(nodeRunSetup.NodeRunSetupDifferences("1.0.0", parametersSchemaJson, null, null, true)));
            Assert.Empty(Changes(nodeRunSetup.NodeRunSetupDifferences("1.0.0", null, null, [], null)));
            Assert.Equal([NodeRunSetupChange.NewVersion], Changes(nodeRunSetup.NodeRunSetupDifferences("1.1.0", parametersSchemaJson, null, null, true)));
            Assert.Equal([NodeRunSetupChange.Parameters], Changes(nodeRunSetup.NodeRunSetupDifferences("1.0.0", """{"type":"object","required":["b"]}""", null, null, true)));
            Assert.Equal([NodeRunSetupChange.Machine], Changes(nodeRunSetup.NodeRunSetupDifferences("1.0.0", parametersSchemaJson, "The machine is gone.", null, true)));
            Assert.Equal([NodeRunSetupChange.InputFile], Changes(nodeRunSetup.NodeRunSetupDifferences("1.0.0", parametersSchemaJson, null, ["abc"], true)));
            Assert.Equal([NodeRunSetupChange.SharedData], Changes(nodeRunSetup.NodeRunSetupDifferences("1.0.0", parametersSchemaJson, null, null, false)));
            Assert.Equal([NodeRunSetupChange.Unavailable], Changes(nodeRunSetup.NodeRunSetupDifferences(null, parametersSchemaJson, "The machine is gone.", ["abc"], false)));
            Assert.Equal(
                [NodeRunSetupChange.NewVersion, NodeRunSetupChange.Parameters, NodeRunSetupChange.Machine, NodeRunSetupChange.InputFile, NodeRunSetupChange.SharedData],
                Changes(nodeRunSetup.NodeRunSetupDifferences("2.0.0", """{"type":"object","required":["b"]}""", "The machine is gone.", ["abc"], false)));
            Assert.Null(((NodeRunSetup?)null).NodeRunSetupDifferences("1.0.0", null, null, null, null));
        }
    }
}
