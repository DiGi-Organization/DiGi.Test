using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.Linq;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the solve options default to the batch solve's values, survive a string round trip and <c>SerializationCheck</c>, and that the copy constructor copies every member and holds its own radius list (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [Fact]
        public void BuildingSolarRadiationSolveOptions_Serialization()
        {
            BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions_Default = new();
            PostgreSQLBuildingSolarRadiationSolveOptions postgreSQLBuildingSolarRadiationSolveOptions = new();
            Assert.Equal(postgreSQLBuildingSolarRadiationSolveOptions.BatchSize, buildingSolarRadiationSolveOptions_Default.BuildingBatchSize);
            Assert.Equal(postgreSQLBuildingSolarRadiationSolveOptions.BuildingCountMax, buildingSolarRadiationSolveOptions_Default.BuildingCountMax);
            Assert.Equal(postgreSQLBuildingSolarRadiationSolveOptions.CasterTriangleCountMax, buildingSolarRadiationSolveOptions_Default.CasterTriangleCountMax);
            Assert.Equal(postgreSQLBuildingSolarRadiationSolveOptions.MaxDegreeOfParallelism, buildingSolarRadiationSolveOptions_Default.MaxDegreeOfParallelism);
            Assert.Equal(postgreSQLBuildingSolarRadiationSolveOptions.Radii, buildingSolarRadiationSolveOptions_Default.Radii);
            Assert.Equal(postgreSQLBuildingSolarRadiationSolveOptions.ReceiverCountMax, buildingSolarRadiationSolveOptions_Default.ReceiverCountMax);

            BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions = new()
            {
                BuildingBatchSize = 40,
                BuildingCountMax = 500,
                CasterTriangleCountMax = 64_000,
                MaxDegreeOfParallelism = 6,
                Radii = [0, 50, 200],
                ReceiverCountMax = 250,
            };

            BuildingSolarRadiationSolveOptions? buildingSolarRadiationSolveOptions_Json = Core.Convert.ToDiGi<BuildingSolarRadiationSolveOptions>(Core.Convert.ToSystem_String(buildingSolarRadiationSolveOptions))?.FirstOrDefault();
            Assert.NotNull(buildingSolarRadiationSolveOptions_Json);

            foreach (BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions_Temp in new BuildingSolarRadiationSolveOptions[] { buildingSolarRadiationSolveOptions_Json, new(buildingSolarRadiationSolveOptions) })
            {
                Assert.Equal(40, buildingSolarRadiationSolveOptions_Temp.BuildingBatchSize);
                Assert.Equal(500, buildingSolarRadiationSolveOptions_Temp.BuildingCountMax);
                Assert.Equal(64_000, buildingSolarRadiationSolveOptions_Temp.CasterTriangleCountMax);
                Assert.Equal(6, buildingSolarRadiationSolveOptions_Temp.MaxDegreeOfParallelism);
                Assert.Equal([0, 50, 200], buildingSolarRadiationSolveOptions_Temp.Radii);
                Assert.Equal(250, buildingSolarRadiationSolveOptions_Temp.ReceiverCountMax);
                Assert.NotSame(buildingSolarRadiationSolveOptions.Radii, buildingSolarRadiationSolveOptions_Temp.Radii);
            }

            Core.xUnit.Query.SerializationCheck(buildingSolarRadiationSolveOptions);
        }
    }
}
