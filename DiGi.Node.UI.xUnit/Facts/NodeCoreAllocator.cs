using DiGi.Node.UI.Classes;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the size of a grant on computers of several sizes: what is asked for, at most one processor group.
        /// </summary>
        /// <param name="groups">The number of processor groups.</param>
        /// <param name="cores">The number of physical cores of each group.</param>
        /// <param name="threadsPerCore">The number of threads of each core.</param>
        /// <param name="threads">The threads asked for.</param>
        /// <param name="expected">The threads expected.</param>
        [Theory]
        [InlineData(1, 16, 2, 24, 24)]
        [InlineData(1, 16, 2, 32, 32)]
        [InlineData(1, 16, 2, 40, 32)]
        [InlineData(1, 16, 2, 1, 1)]
        [InlineData(1, 32, 2, 64, 64)]
        [InlineData(2, 24, 2, 96, 48)]
        [InlineData(2, 32, 2, 96, 64)]
        [InlineData(2, 64, 1, 64, 64)]
        public void NodeCoreAllocator_Size(int groups, int cores, int threadsPerCore, int threads, int expected)
        {
            NodeCoreAllocator nodeCoreAllocator = new(Cores(groups, cores, threadsPerCore));

            Assert.True(nodeCoreAllocator.TryTake(Guid.NewGuid(), threads, 1, out NodeCoreGrant? nodeCoreGrant));
            Assert.Equal(expected, nodeCoreGrant!.Threads);
        }

        /// <summary>
        /// Verifies that jobs never share a logical processor, that a job gets what is left but not less than its minimum, and that released ones are free again.
        /// </summary>
        [Fact]
        public void NodeCoreAllocator_Disjoint()
        {
            NodeCoreAllocator nodeCoreAllocator = new(Cores(1, 16, 2));
            Guid jobId_1 = Guid.NewGuid();
            Guid jobId_2 = Guid.NewGuid();

            Assert.True(nodeCoreAllocator.TryTake(jobId_1, 13, 1, out NodeCoreGrant? nodeCoreGrant_1));
            Assert.True(nodeCoreAllocator.TryTake(jobId_2, 24, 2, out NodeCoreGrant? nodeCoreGrant_2));
            Assert.Equal((13, 19), (nodeCoreGrant_1!.Threads, nodeCoreGrant_2!.Threads));
            Assert.Equal(0UL, nodeCoreGrant_1.Mask & nodeCoreGrant_2.Mask);

            Assert.False(nodeCoreAllocator.TryTake(Guid.NewGuid(), 1, 1, out NodeCoreGrant? nodeCoreGrant_3));
            Assert.Null(nodeCoreGrant_3);

            nodeCoreAllocator.Release(jobId_1);
            nodeCoreAllocator.Release(Guid.NewGuid());
            Assert.False(nodeCoreAllocator.TryTake(Guid.NewGuid(), 20, 14, out _));
            Assert.True(nodeCoreAllocator.TryTake(Guid.NewGuid(), 20, 13, out nodeCoreGrant_3));
            Assert.Equal(nodeCoreGrant_1.Mask, nodeCoreGrant_3!.Mask);
        }

        /// <summary>
        /// Verifies that whole physical cores go first and that an odd thread goes to a core already shared before another one is split.
        /// </summary>
        [Fact]
        public void NodeCoreAllocator_WholeCores()
        {
            NodeCoreAllocator nodeCoreAllocator = new(Cores(1, 4, 2));

            Assert.True(nodeCoreAllocator.TryTake(Guid.NewGuid(), 1, 1, out NodeCoreGrant? nodeCoreGrant_1));
            Assert.True(nodeCoreAllocator.TryTake(Guid.NewGuid(), 3, 1, out NodeCoreGrant? nodeCoreGrant_2));
            Assert.True(nodeCoreAllocator.TryTake(Guid.NewGuid(), 4, 1, out NodeCoreGrant? nodeCoreGrant_3));

            Assert.Equal(0b00000001UL, nodeCoreGrant_1!.Mask);
            Assert.Equal(0b00001110UL, nodeCoreGrant_2!.Mask);
            Assert.Equal(0b11110000UL, nodeCoreGrant_3!.Mask);
        }

        /// <summary>
        /// Verifies that a small job goes to the fuller group, so that a large one still finds a whole group.
        /// </summary>
        [Fact]
        public void NodeCoreAllocator_Groups()
        {
            NodeCoreAllocator nodeCoreAllocator = new(Cores(2, 32, 2));

            Assert.True(nodeCoreAllocator.TryTake(Guid.NewGuid(), 8, 1, out NodeCoreGrant? nodeCoreGrant_1));
            Assert.True(nodeCoreAllocator.TryTake(Guid.NewGuid(), 8, 1, out NodeCoreGrant? nodeCoreGrant_2));
            Assert.True(nodeCoreAllocator.TryTake(Guid.NewGuid(), 64, 64, out NodeCoreGrant? nodeCoreGrant_3));

            Assert.Equal(nodeCoreGrant_1!.Group, nodeCoreGrant_2!.Group);
            Assert.NotEqual(nodeCoreGrant_1.Group, nodeCoreGrant_3!.Group);
            Assert.Equal(ulong.MaxValue, nodeCoreGrant_3.Mask);
        }

        /// <summary>
        /// Verifies what cannot be granted: no cores, no threads, less than the minimum, or a second grant for one job.
        /// </summary>
        [Fact]
        public void NodeCoreAllocator_Refused()
        {
            Assert.False(new NodeCoreAllocator(null).TryTake(Guid.NewGuid(), 1, 1, out _));

            NodeCoreAllocator nodeCoreAllocator = new(Cores(1, 4, 2));
            Guid jobId = Guid.NewGuid();
            Assert.False(nodeCoreAllocator.TryTake(jobId, 0, 0, out _));
            Assert.False(nodeCoreAllocator.TryTake(jobId, 2, 3, out _));
            Assert.False(nodeCoreAllocator.TryTake(jobId, 9, 9, out _));
            Assert.True(nodeCoreAllocator.TryTake(jobId, 2, 2, out _));
            Assert.False(nodeCoreAllocator.TryTake(jobId, 2, 2, out _));
        }

        private static List<NodeProcessorCore> Cores(int groups, int cores, int threadsPerCore)
        {
            ulong mask = (1UL << threadsPerCore) - 1;
            List<NodeProcessorCore> result = [];
            for (int i = 0; i < groups; i++)
            {
                for (int j = 0; j < cores; j++)
                {
                    result.Add(new NodeProcessorCore((ushort)i, BitOperations.RotateLeft(mask, j * threadsPerCore)));
                }
            }

            return result;
        }
    }
}
