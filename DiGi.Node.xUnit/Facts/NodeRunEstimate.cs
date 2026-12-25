using DiGi.Node.Classes;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that without three finished jobs there is an amount and a machine count, but no time (25 §3.2).
        /// </summary>
        [Fact]
        public void NodeRunEstimate_WithoutHistory_HasNoRange()
        {
            NodeRunEstimate? nodeRunEstimate = new List<NodeRunStep> { new(6, 6, 600, TestNodeRunMeasures(100, 100), [new NodeRunMachine("Alpha", 1000, 1, 1)]) }.NodeRunEstimate();

            Assert.NotNull(nodeRunEstimate);
            Assert.Equal(6, nodeRunEstimate.ElementCount);
            Assert.Equal(600, nodeRunEstimate.UnitCount);
            Assert.Equal(1, nodeRunEstimate.MachineCount);
            Assert.Equal(2, nodeRunEstimate.MeasureCount);
            Assert.Null(nodeRunEstimate.MinimumSeconds);
            Assert.Null(nodeRunEstimate.MaximumSeconds);
            Assert.Null(new List<NodeRunStep>().NodeRunEstimate());
        }

        /// <summary>
        /// Verifies the time of one slow machine from its own history: units × work per unit / (speed × threads), rounded to 5 minutes below an hour.
        /// </summary>
        [Fact]
        public void NodeRunEstimate_OneMachine()
        {
            // 2 cpu seconds per unit at speed 1000 is 2000 work; 1000 units on a machine of speed 500 with 1 thread take 4000 s.
            NodeRunEstimate? nodeRunEstimate = new List<NodeRunStep> { new(10, 10, 1000, TestNodeRunMeasures(2, 2, 2), [new NodeRunMachine("Slow", 500, 1, 1)]) }.NodeRunEstimate();

            Assert.Equal("Slow", nodeRunEstimate!.MachineName);
            Assert.Equal(3600, nodeRunEstimate.MinimumSeconds);
            Assert.Equal(4200, nodeRunEstimate.MaximumSeconds);
            Assert.Equal(1000, nodeRunEstimate.DownloadBytes);
            Assert.Equal(2000, nodeRunEstimate.UploadBytes);
        }

        /// <summary>
        /// Verifies that two machines share the units by their speed, and that no more job slots than jobs count.
        /// </summary>
        [Fact]
        public void NodeRunEstimate_TwoMachinesOfDifferentSpeed()
        {
            List<NodeRunMachine> nodeRunMachines = [new NodeRunMachine("Fast", 1500, 1, 1), new NodeRunMachine("Slow", 500, 1, 1)];

            // 1000 units × 2000 work / (1500 + 500) = 1000 s, outwards to steps of 5 minutes.
            NodeRunEstimate? nodeRunEstimate = new List<NodeRunStep> { new(10, 10, 1000, TestNodeRunMeasures(2, 2, 2), nodeRunMachines) }.NodeRunEstimate();
            Assert.Equal(2, nodeRunEstimate!.MachineCount);
            Assert.Null(nodeRunEstimate.MachineName);
            Assert.Equal(900, nodeRunEstimate.MinimumSeconds);
            Assert.Equal(1200, nodeRunEstimate.MaximumSeconds);

            // One job can use only one of them, the faster one.
            nodeRunEstimate = new List<NodeRunStep> { new(1, 1, 1000, TestNodeRunMeasures(2, 2, 2), nodeRunMachines) }.NodeRunEstimate();
            Assert.Equal(1200, nodeRunEstimate!.MinimumSeconds);
            Assert.Equal(1500, nodeRunEstimate.MaximumSeconds);
        }

        /// <summary>
        /// Verifies that the range widens when jobs with different numbers of threads disagree about the work per unit.
        /// </summary>
        [Fact]
        public void NodeRunEstimate_DisagreeingThreadsWidenTheRange()
        {
            // Eight jobs with one thread and two with eight: the percentiles alone would stay at 2 s per unit.
            List<NodeRunMeasure> nodeRunMeasures = [.. TestNodeRunMeasures(2, 2, 2, 2, 2, 2, 2, 2), new NodeRunMeasure(800, 1000, 100, 1, 8), new NodeRunMeasure(800, 1000, 100, 1, 8)];

            NodeRunEstimate? nodeRunEstimate = new List<NodeRunStep> { new(10, 10, 1000, nodeRunMeasures, [new NodeRunMachine("Alpha", 1000, 1, 1)]) }.NodeRunEstimate();

            Assert.Equal(1800, nodeRunEstimate!.MinimumSeconds);
            Assert.Equal(8400, nodeRunEstimate.MaximumSeconds);
        }

        // Jobs that used these CPU seconds for one unit each, on a machine of speed 1000 with one thread, with 1 byte in and 2 bytes out per unit.
        private static List<NodeRunMeasure> TestNodeRunMeasures(params double[] cpuSecondsPerUnit)
        {
            return [.. cpuSecondsPerUnit.Select(x => new NodeRunMeasure(x * 100, 1000, 100, 1, 1, 100, 200))];
        }
    }
}
