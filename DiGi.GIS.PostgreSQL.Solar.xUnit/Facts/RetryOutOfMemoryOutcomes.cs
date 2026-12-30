using DiGi.Analytical.Building.Classes;
using DiGi.EPW.Classes;
using DiGi.GIS.PostgreSQL.Solar.Compute;
using DiGi.Geometry.Spatial.Classes;
using DiGi.GIS.Analytical.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.GIS.PostgreSQL.Solar.Enums;
using System;
using System.Collections.Generic;
using System.Threading;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that an outcome whose exception was an <see cref="OutOfMemoryException"/> is solved once more on its own and comes back as a solved outcome carrying the very job that ran out of memory, while the caller's own list still holds the fabricated failed outcome - the pass never changes an outcome in place - and that a token cancelled before the pass starts leaves that same fabricated instance at index 0, the pass stopping before it begins (DiGi-Organization/DiGi.Node#59).
        /// </summary>
        [MediumFact]
        public void RetryOutOfMemoryOutcomes_Retried()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();

            BuildingModel buildingModel = SolarFixture_Box("R1", 0, 0, 10, 10, 10);
            Dictionary<string, Vector3D>? normals = buildingModel.SolarReceiverNormals();
            Assert.NotNull(normals);

            List<(BuildingModel BuildingModel, double XMin, double YMin, double XMax, double YMax)> neighbours = [SolarFixture_Neighbour(buildingModel)];

            BuildingSolarRadiationSolveJob buildingSolarRadiationSolveJob = new(buildingModel, "R1", normals, 0, 1, 7, ePWFile);

            // CA2201 reserves the runtime exception types against a `new` expression; the fact needs a real one, so it is created through the runtime instead.
            OutOfMemoryException outOfMemoryException = Activator.CreateInstance<OutOfMemoryException>();

            BuildingSolarRadiationSolveOutcome buildingSolarRadiationSolveOutcome_Fabricated = new(buildingSolarRadiationSolveJob, BuildingSolarRadiationSolveOutcomeType.Failed, null, "ran out of memory", outOfMemoryException, 0, 0);

            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes = [buildingSolarRadiationSolveOutcome_Fabricated];

            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes_Retried = buildingSolarRadiationSolveOutcomes.RetryOutOfMemoryOutcomes(neighbours, 32_000);

            Assert.Single(buildingSolarRadiationSolveOutcomes_Retried);

            BuildingSolarRadiationSolveOutcome buildingSolarRadiationSolveOutcome_Retried = buildingSolarRadiationSolveOutcomes_Retried[0];
            Assert.NotSame(buildingSolarRadiationSolveOutcome_Fabricated, buildingSolarRadiationSolveOutcome_Retried);
            Assert.Equal(BuildingSolarRadiationSolveOutcomeType.Solved, buildingSolarRadiationSolveOutcome_Retried.BuildingSolarRadiationSolveOutcomeType);
            Assert.NotNull(buildingSolarRadiationSolveOutcome_Retried.BuildingSolarRadiationResult);
            Assert.Same(buildingSolarRadiationSolveJob, buildingSolarRadiationSolveOutcome_Retried.BuildingSolarRadiationSolveJob);

            // The caller's own list is left as it was: the pass works on a copy.
            Assert.Same(buildingSolarRadiationSolveOutcome_Fabricated, buildingSolarRadiationSolveOutcomes[0]);

            using CancellationTokenSource cancellationTokenSource = new();
            cancellationTokenSource.Cancel();

            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes_Cancelled = buildingSolarRadiationSolveOutcomes.RetryOutOfMemoryOutcomes(neighbours, 32_000, cancellationToken: cancellationTokenSource.Token);

            Assert.Single(buildingSolarRadiationSolveOutcomes_Cancelled);
            Assert.Same(buildingSolarRadiationSolveOutcome_Fabricated, buildingSolarRadiationSolveOutcomes_Cancelled[0]);
        }

        /// <summary>
        /// Verifies that only the outcomes that ran out of memory are re-solved: a failure caused by an <see cref="InvalidOperationException"/> and a solved outcome with no result are handed back as the very instances that went in, at the very indexes they went in at (DiGi-Organization/DiGi.Node#59).
        /// </summary>
        [Fact]
        public void RetryOutOfMemoryOutcomes_NotRetried()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();

            BuildingModel buildingModel_1 = SolarFixture_Box("R1", 0, 0, 10, 10, 10);
            BuildingModel buildingModel_2 = SolarFixture_Box("R2", 20, 0, 10, 10, 15);

            Dictionary<string, Vector3D>? normals_1 = buildingModel_1.SolarReceiverNormals();
            Dictionary<string, Vector3D>? normals_2 = buildingModel_2.SolarReceiverNormals();
            Assert.NotNull(normals_1);
            Assert.NotNull(normals_2);

            List<(BuildingModel BuildingModel, double XMin, double YMin, double XMax, double YMax)> neighbours = [SolarFixture_Neighbour(buildingModel_1), SolarFixture_Neighbour(buildingModel_2)];

            List<BuildingSolarRadiationSolveJob> buildingSolarRadiationSolveJobs =
            [
                new BuildingSolarRadiationSolveJob(buildingModel_1, "R1", normals_1, 0, 1, 7, ePWFile),
                new BuildingSolarRadiationSolveJob(buildingModel_2, "R2", normals_2, 0, 1, 7, ePWFile),
            ];

            BuildingSolarRadiationSolveOutcome buildingSolarRadiationSolveOutcome_1 = new(buildingSolarRadiationSolveJobs[0], BuildingSolarRadiationSolveOutcomeType.Failed, null, "not an out of memory", new InvalidOperationException(), 0, 0);
            BuildingSolarRadiationSolveOutcome buildingSolarRadiationSolveOutcome_2 = new(buildingSolarRadiationSolveJobs[1], BuildingSolarRadiationSolveOutcomeType.Solved, null, null, null, 0, 0);

            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes = [buildingSolarRadiationSolveOutcome_1, buildingSolarRadiationSolveOutcome_2];

            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes_Retried = buildingSolarRadiationSolveOutcomes.RetryOutOfMemoryOutcomes(neighbours, 32_000);

            Assert.Equal(2, buildingSolarRadiationSolveOutcomes_Retried.Count);
            Assert.Same(buildingSolarRadiationSolveOutcome_1, buildingSolarRadiationSolveOutcomes_Retried[0]);
            Assert.Same(buildingSolarRadiationSolveOutcome_2, buildingSolarRadiationSolveOutcomes_Retried[1]);
        }

        /// <summary>
        /// Verifies that a job which runs out of memory again keeps its own second failure: the outcome that comes back is a new instance, of type Failed, with no exception of its own - the second failure is for lack of a receiving surface, not for lack of memory - and the returned list counts no out of memory outcome at all (DiGi-Organization/DiGi.Node#59).
        /// </summary>
        [MediumFact]
        public void RetryOutOfMemoryOutcomes_StillFails()
        {
            EPWFile ePWFile = SolarFixture_EPWFile();

            BuildingModel buildingModel = SolarFixture_Box("R1", 0, 0, 10, 10, 10);

            List<(BuildingModel BuildingModel, double XMin, double YMin, double XMax, double YMax)> neighbours = [SolarFixture_Neighbour(buildingModel)];

            BuildingSolarRadiationSolveJob buildingSolarRadiationSolveJob = new(buildingModel, "R1", new Dictionary<string, Vector3D>(), 0, 1, 7, ePWFile);

            // CA2201 reserves the runtime exception types against a `new` expression; the fact needs a real one, so it is created through the runtime instead.
            OutOfMemoryException outOfMemoryException = Activator.CreateInstance<OutOfMemoryException>();

            BuildingSolarRadiationSolveOutcome buildingSolarRadiationSolveOutcome_Fabricated = new(buildingSolarRadiationSolveJob, BuildingSolarRadiationSolveOutcomeType.Failed, null, "ran out of memory", outOfMemoryException, 0, 0);

            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes = [buildingSolarRadiationSolveOutcome_Fabricated];

            List<BuildingSolarRadiationSolveOutcome> buildingSolarRadiationSolveOutcomes_Retried = buildingSolarRadiationSolveOutcomes.RetryOutOfMemoryOutcomes(neighbours, 32_000);

            Assert.Single(buildingSolarRadiationSolveOutcomes_Retried);

            BuildingSolarRadiationSolveOutcome buildingSolarRadiationSolveOutcome_Retried = buildingSolarRadiationSolveOutcomes_Retried[0];
            Assert.NotSame(buildingSolarRadiationSolveOutcome_Fabricated, buildingSolarRadiationSolveOutcome_Retried);
            Assert.Equal(BuildingSolarRadiationSolveOutcomeType.Failed, buildingSolarRadiationSolveOutcome_Retried.BuildingSolarRadiationSolveOutcomeType);
            Assert.Null(buildingSolarRadiationSolveOutcome_Retried.Exception);
            Assert.Same(buildingSolarRadiationSolveJob, buildingSolarRadiationSolveOutcome_Retried.BuildingSolarRadiationSolveJob);

            Assert.Equal(0, Compute.Query.OutOfMemoryCount(buildingSolarRadiationSolveOutcomes_Retried));
        }

        /// <summary>
        /// Verifies that the pass over no outcomes returns no outcomes: null in, empty out; an empty list in, empty out (DiGi-Organization/DiGi.Node#59).
        /// </summary>
        [Fact]
        public void RetryOutOfMemoryOutcomes_Empty()
        {
            Assert.Empty(Compute.Query.RetryOutOfMemoryOutcomes(null, null, 32_000));
            Assert.Empty(new List<BuildingSolarRadiationSolveOutcome>().RetryOutOfMemoryOutcomes(null, 32_000));
        }
    }
}