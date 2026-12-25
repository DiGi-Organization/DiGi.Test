using DiGi.Node.Classes;
using System.Collections.Generic;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Every setting a route can list has a meaning for the page that shows it, and a setting only the person at the machine changes has none.
        /// </summary>
        [Fact]
        public void NodeSettingDescription()
        {
            List<NodeSettingDefinition> nodeSettingDefinitions = DiGi.Node.Create.NodeSettingDefinitions();

            Assert.All(nodeSettingDefinitions, x =>
            {
                string? description = DiGi.Node.Query.NodeSettingDescription(x.Key);

                if (x.NodeSettingSources is { Count: > 0 })
                {
                    Assert.False(string.IsNullOrWhiteSpace(description), x.Key);
                }
                else
                {
                    Assert.Null(description);
                }
            });

            Assert.Null(DiGi.Node.Query.NodeSettingDescription(null));
            Assert.Null(DiGi.Node.Query.NodeSettingDescription("no.such.setting"));
        }
    }
}
