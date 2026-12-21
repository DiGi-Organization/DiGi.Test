using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a key finds its definition exactly as written, and that an unknown, empty, differently cased or padded key finds none.
        /// </summary>
        /// <param name="key">The key to look up.</param>
        /// <param name="expected">The expected answer whether a definition is found.</param>
        [Theory]
        [InlineData("jobs.maxActive", true)]
        [InlineData("retention.jobDays", true)]
        [InlineData("notify.longJobMinutes", true)]
        [InlineData("MaxCpuPercent", true)]
        [InlineData("Jobs.MaxActive", false)]
        [InlineData(" jobs.maxActive", false)]
        [InlineData("jobs.unknown", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void NodeSettingDefinition_Lookup(string? key, bool expected)
        {
            NodeSettingDefinition? nodeSettingDefinition = Query.NodeSettingDefinition(key);

            Assert.Equal(expected, nodeSettingDefinition is not null);
            if (nodeSettingDefinition is not null)
            {
                Assert.Equal(key, nodeSettingDefinition.Key);
            }
        }

        /// <summary>
        /// Verifies that every definition of the list is found by its own key, and that the settings at the machine have no level a route could store a value at.
        /// </summary>
        [Fact]
        public void NodeSettingDefinition_EveryKeyIsFound()
        {
            foreach (NodeSettingDefinition nodeSettingDefinition in Create.NodeSettingDefinitions())
            {
                Assert.Equal(nodeSettingDefinition.Key, Query.NodeSettingDefinition(nodeSettingDefinition.Key)!.Key);
            }

            Assert.Equal(["MaxCpuPercent", "QuietWhileWorking", "LogDays"], new[] { "MaxCpuPercent", "QuietWhileWorking", "LogDays" }.Where(x => Query.NodeSettingDefinition(x)!.NodeSettingSources!.Count == 0));
            Assert.Contains(NodeSettingSource.User, Query.NodeSettingDefinition("retention.jobDays")!.NodeSettingSources!);
        }
    }
}
