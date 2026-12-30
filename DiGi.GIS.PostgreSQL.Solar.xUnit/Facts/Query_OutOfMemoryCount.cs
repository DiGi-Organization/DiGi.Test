using DiGi.GIS.Analytical.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.GIS.PostgreSQL.Solar.Compute;
using DiGi.GIS.PostgreSQL.Solar.Enums;
using DiGi.Geometry.Spatial.Classes;
using System;
using System.Collections.Generic;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <c>Query.OutOfMemoryCount</c>, the batch count of building and radius solves that ended for lack of memory (DiGi-Organization/DiGi.Node#59).
        /// <para>Of five outcomes - one failed with a real <see cref="OutOfMemoryException"/>, one failed with an ordinary <see cref="InvalidOperationException"/>, one solved with a null result and null exception, one failed with an <see cref="OutOfMemoryException"/> nested as the <see cref="Exception.InnerException"/> of an <see cref="InvalidOperationException"/>, and one not solvable with a null exception - exactly the two memory failures are counted. A null sequence counts 0.</para>
        /// </summary>
        [Fact]
        public void Query_OutOfMemoryCount()
        {
            Dictionary<string, Vector3D>? vector3Ds = SolarFixture_Box("box", 0, 0, 10, 10, 10).SolarReceiverNormals();
            Assert.NotNull(vector3Ds);

            BuildingSolarRadiationSolveJob buildingSolarRadiationSolveJob = new(SolarFixture_Box("box", 0, 0, 10, 10, 10), "box", vector3Ds, 0, 1, 7, SolarFixture_EPWFile());

#pragma warning disable CA2201 // OutOfMemoryException is reserved by the runtime; the fact needs instances to count against
            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes =
            [
                new(buildingSolarRadiationSolveJob, BuildingSolarRadiationSolveOutcomeType.Failed, null, null, Activator.CreateInstance<OutOfMemoryException>(), 0, 0),
                new(buildingSolarRadiationSolveJob, BuildingSolarRadiationSolveOutcomeType.Failed, null, null, new InvalidOperationException("ordinary"), 0, 0),
                new(buildingSolarRadiationSolveJob, BuildingSolarRadiationSolveOutcomeType.Solved, null, null, null, 0, 0),
                new(buildingSolarRadiationSolveJob, BuildingSolarRadiationSolveOutcomeType.Failed, null, null, new InvalidOperationException("wrapped", Activator.CreateInstance<OutOfMemoryException>()), 0, 0),
                new(buildingSolarRadiationSolveJob, BuildingSolarRadiationSolveOutcomeType.NotSolvable, null, null, null, 0, 0)
            ];
#pragma warning restore CA2201

            Assert.Equal(2, buildingSolarRadiationSolveOutcomes.OutOfMemoryCount());
            Assert.Equal(0, ((IEnumerable<BuildingSolarRadiationSolveOutcome>?)null).OutOfMemoryCount());
        }

        /// <summary>
        /// Tests <c>Query.OutOfMemoryCount</c> for an empty batch (DiGi-Organization/DiGi.Node#59).
        /// <para>An empty sequence of outcomes carries no failures, so it counts 0.</para>
        /// </summary>
        [Fact]
        public void Query_OutOfMemoryCount_Empty()
        {
            Assert.Equal(0, new List<BuildingSolarRadiationSolveOutcome>().OutOfMemoryCount());
        }
    }
}
