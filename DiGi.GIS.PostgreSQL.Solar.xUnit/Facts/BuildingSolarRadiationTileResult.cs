using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.Linq;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a tile result survives a string round trip and <c>SerializationCheck</c>, and that the copy constructor copies every member and holds its own results (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [MediumFact]
        public void BuildingSolarRadiationTileResult_Serialization()
        {
            GIS.Classes.BuildingSolarRadiationResult buildingSolarRadiationResult = new("R0", 3, 11, 50, 1, GIS.Enums.WeatherSourceType.EPW, "7", null, null, null, null, []);
            BuildingSolarRadiationTileResult buildingSolarRadiationTileResult = new(3, [buildingSolarRadiationResult, null], 5, 4, 3, 2, 1, ["R1: not solvable, it cannot be located"], 1);
            Assert.NotSame(buildingSolarRadiationResult, buildingSolarRadiationTileResult.GetBuildingSolarRadiationResults(false)![0]);

            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult_Json = Core.Convert.ToDiGi<BuildingSolarRadiationTileResult>(Core.Convert.ToSystem_String(buildingSolarRadiationTileResult))?.FirstOrDefault();
            Assert.NotNull(buildingSolarRadiationTileResult_Json);

            foreach (BuildingSolarRadiationTileResult buildingSolarRadiationTileResult_Temp in new BuildingSolarRadiationTileResult[] { buildingSolarRadiationTileResult_Json, new(buildingSolarRadiationTileResult) })
            {
                Assert.Equal(3, buildingSolarRadiationTileResult_Temp.CountyId);
                Assert.Equal(1, buildingSolarRadiationTileResult_Temp.SolvedCount);
                Assert.Equal(5, buildingSolarRadiationTileResult_Temp.ProcessedBuildingCount);
                Assert.Equal(4, buildingSolarRadiationTileResult_Temp.SkippedExistingCount);
                Assert.Equal(3, buildingSolarRadiationTileResult_Temp.NotSolvableCount);
                Assert.Equal(2, buildingSolarRadiationTileResult_Temp.OverCeilingCount);
                Assert.Equal(1, buildingSolarRadiationTileResult_Temp.FailedCount);
                Assert.Equal(1, buildingSolarRadiationTileResult_Temp.OutOfMemoryCount);
                Assert.Equal(["R1: not solvable, it cannot be located"], buildingSolarRadiationTileResult_Temp.FailureSamples);
                Assert.Equal("R0", buildingSolarRadiationTileResult_Temp.BuildingSolarRadiationResults![0].Reference);
                Assert.NotSame(buildingSolarRadiationTileResult.GetBuildingSolarRadiationResults(false)![0], buildingSolarRadiationTileResult_Temp.GetBuildingSolarRadiationResults(false)![0]);
            }

            Core.xUnit.Query.SerializationCheck(buildingSolarRadiationTileResult);

            // A result stored before the count existed (DiGi-Organization/DiGi.Node#59): the key is missing and reads 0.
            string? json = Core.Convert.ToSystem_String(buildingSolarRadiationTileResult);
            Assert.NotNull(json);
            System.Text.Json.Nodes.JsonObject? jsonObject = System.Text.Json.Nodes.JsonNode.Parse(json)?.AsObject();
            Assert.NotNull(jsonObject);
            jsonObject.Remove(nameof(BuildingSolarRadiationTileResult.OutOfMemoryCount));
            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult_NoCount = Core.Convert.ToDiGi<BuildingSolarRadiationTileResult>(jsonObject.ToJsonString())?.FirstOrDefault();
            Assert.NotNull(buildingSolarRadiationTileResult_NoCount);
            Assert.Equal(0, buildingSolarRadiationTileResult_NoCount.OutOfMemoryCount);
        }
    }
}
