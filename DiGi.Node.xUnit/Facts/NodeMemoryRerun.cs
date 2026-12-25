using DiGi.Node.Classes;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what a failed single job is offered: twice the memory, at most the upper end of the manifest, and only when a machine gives that much (25 §2).
        /// </summary>
        [Fact]
        public void NodeMemoryRerun_TwiceTheLimitWithinTheUpperEnd()
        {
            NodeMemoryRerun nodeMemoryRerun = Create.NodeMemoryRerun(4096, 16384, [8192])!;
            Assert.Equal(8192, nodeMemoryRerun.MemoryMiB);
            Assert.True(nodeMemoryRerun.IsPossible);

            Assert.Equal(12288, Create.NodeMemoryRerun(8192, 12288, [16384])!.MemoryMiB);
            Assert.False(Create.NodeMemoryRerun(4096, 16384, [6000, 4096])!.IsPossible);
            Assert.False(Create.NodeMemoryRerun(16384, 16384, [65536])!.IsPossible);
            Assert.False(Create.NodeMemoryRerun(4096, null, [65536])!.IsPossible);
            Assert.NotNull(Create.NodeMemoryRerun(4096, null, [65536])!.Message);
            Assert.Null(Create.NodeMemoryRerun(0, 16384, [65536]));
        }
    }
}
