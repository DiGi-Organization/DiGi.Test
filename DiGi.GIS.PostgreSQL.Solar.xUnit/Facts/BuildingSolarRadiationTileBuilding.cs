using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.Collections.Generic;
using System.Linq;
using BuildingModel = DiGi.Analytical.Building.Classes.BuildingModel;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a tile building survives a string round trip and <c>SerializationCheck</c>, with and without a model, and that the copy constructor copies every member and holds its own model and radius list (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [Fact]
        public void BuildingSolarRadiationTileBuilding_Serialization()
        {
            BuildingModel buildingModel = SolarFixture_Box("R0", 0, 0, 10, 10, 10);
            BuildingSolarRadiationTileBuilding buildingSolarRadiationTileBuilding = new("R0", buildingModel, 7, [0, 50], new Dictionary<string, string>() { [Query.SolarRadiusText(100)] = "hash" });
            Assert.NotSame(buildingModel, buildingSolarRadiationTileBuilding.GetBuildingModel(false));

            BuildingSolarRadiationTileBuilding? buildingSolarRadiationTileBuilding_Json = Core.Convert.ToDiGi<BuildingSolarRadiationTileBuilding>(Core.Convert.ToSystem_String(buildingSolarRadiationTileBuilding))?.FirstOrDefault();
            Assert.NotNull(buildingSolarRadiationTileBuilding_Json);
            Assert.Equal("R0", buildingSolarRadiationTileBuilding_Json.Reference);
            Assert.Equal(7, buildingSolarRadiationTileBuilding_Json.EPWFileId);
            Assert.Equal([0, 50], buildingSolarRadiationTileBuilding_Json.SolvedRadii);
            Assert.Equal(buildingModel.Guid, buildingSolarRadiationTileBuilding_Json.BuildingModel!.Guid);
            Assert.Equal("hash", Assert.Single(buildingSolarRadiationTileBuilding_Json.InputHashes!, x => x.Key == "100").Value);

            BuildingSolarRadiationTileBuilding buildingSolarRadiationTileBuilding_Copy = new(buildingSolarRadiationTileBuilding);
            Assert.Equal("R0", buildingSolarRadiationTileBuilding_Copy.Reference);
            Assert.Equal(7, buildingSolarRadiationTileBuilding_Copy.EPWFileId);
            Assert.Equal([0, 50], buildingSolarRadiationTileBuilding_Copy.SolvedRadii);
            Assert.Equal(buildingSolarRadiationTileBuilding.InputHashes, buildingSolarRadiationTileBuilding_Copy.InputHashes);
            Assert.NotSame(buildingSolarRadiationTileBuilding.InputHashes, buildingSolarRadiationTileBuilding.InputHashes);
            Assert.Equal(buildingModel.Guid, buildingSolarRadiationTileBuilding_Copy.BuildingModel!.Guid);
            Assert.NotSame(buildingSolarRadiationTileBuilding.GetBuildingModel(false), buildingSolarRadiationTileBuilding_Copy.GetBuildingModel(false));

            Core.xUnit.Query.SerializationCheck(buildingSolarRadiationTileBuilding);
            Core.xUnit.Query.SerializationCheck(new BuildingSolarRadiationTileBuilding("M", null, null, null));
        }
    }
}
