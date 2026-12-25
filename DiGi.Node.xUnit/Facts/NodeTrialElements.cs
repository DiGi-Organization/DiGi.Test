using System.Collections.Generic;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a trial takes one small, one middle and one large element, the same ones every time (25 §3.3).
        /// </summary>
        [Fact]
        public void NodeTrialElements_SmallMiddleLarge()
        {
            List<long> unitCounts = [50, 10, 90, 30, 70];

            // Small (index 1, 10 units), middle (index 0, 50) and large (index 2, 90).
            Assert.Equal([0, 1, 2], unitCounts.NodeTrialElements(3));
            Assert.Equal(unitCounts.NodeTrialElements(3), unitCounts.NodeTrialElements(3));
            Assert.Equal([0], unitCounts.NodeTrialElements(1));
            Assert.Equal([0, 1], new List<long> { 5, 3 }.NodeTrialElements(3));
            Assert.Empty(new List<long>().NodeTrialElements(3));
        }
    }
}
