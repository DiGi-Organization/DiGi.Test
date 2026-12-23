using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.Linq;
using BuildingModel = DiGi.Analytical.Building.Classes.BuildingModel;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a tile survives a string round trip and <c>SerializationCheck</c>, and that the copy constructor copies every member and holds its own buildings and models (DiGi.GIS.PostgreSQL#185).
        /// </summary>
        [Fact]
        public void BuildingSolarRadiationTile_Serialization()
        {
            BuildingModel buildingModel = SolarFixture_Box("R0", 0, 0, 10, 10, 10);
            BuildingSolarRadiationTile buildingSolarRadiationTile = new(3, [new BuildingSolarRadiationTileBuilding("R0", buildingModel, 7, [50]), null], [buildingModel, SolarFixture_Box("N", 20, 0, 10, 10, 10), null]);

            Assert.Equal(3, buildingSolarRadiationTile.CountyId);
            Assert.Single(buildingSolarRadiationTile.Buildings!);
            Assert.Equal(2, buildingSolarRadiationTile.BuildingModels_Context!.Count);
            Assert.NotSame(buildingModel, buildingSolarRadiationTile.GetBuildingModels_Context(false)![0]);

            BuildingSolarRadiationTile? buildingSolarRadiationTile_Json = Core.Convert.ToDiGi<BuildingSolarRadiationTile>(Core.Convert.ToSystem_String(buildingSolarRadiationTile))?.FirstOrDefault();
            Assert.NotNull(buildingSolarRadiationTile_Json);
            Assert.Equal(3, buildingSolarRadiationTile_Json.CountyId);
            Assert.Equal("R0", buildingSolarRadiationTile_Json.Buildings![0].Reference);
            Assert.Equal(buildingModel.Guid, buildingSolarRadiationTile_Json.Buildings![0].BuildingModel!.Guid);
            Assert.Equal(2, buildingSolarRadiationTile_Json.BuildingModels_Context!.Count);

            BuildingSolarRadiationTile buildingSolarRadiationTile_Copy = new(buildingSolarRadiationTile);
            Assert.Equal(3, buildingSolarRadiationTile_Copy.CountyId);
            Assert.Equal(Core.Convert.ToSystem_String(buildingSolarRadiationTile), Core.Convert.ToSystem_String(buildingSolarRadiationTile_Copy));
            Assert.NotSame(buildingSolarRadiationTile.GetBuildings(false)![0], buildingSolarRadiationTile_Copy.GetBuildings(false)![0]);
            Assert.NotSame(buildingSolarRadiationTile.GetBuildingModels_Context(false)![0], buildingSolarRadiationTile_Copy.GetBuildingModels_Context(false)![0]);

            Core.xUnit.Query.SerializationCheck(buildingSolarRadiationTile);
        }
    }
}
