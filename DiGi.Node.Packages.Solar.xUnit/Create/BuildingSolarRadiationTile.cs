using DiGi.Analytical.Building.Classes;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.IO;
using System.Linq;
using System.Reflection;

namespace DiGi.Node.Packages.Solar.xUnit
{
    public static partial class Create
    {
        /// <summary>
        /// Makes a tile of the county part 5 with one real building, <c>R0</c>, from the folder <c>files</c>.
        /// </summary>
        /// <returns>The tile.</returns>
        public static BuildingSolarRadiationTile BuildingSolarRadiationTile()
        {
            BuildingModel? buildingModel = Core.Convert.ToDiGi<BuildingModel>(File.ReadAllText(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "BuildingModel_ValidGeometry.json")!))?.FirstOrDefault();
            Assert.NotNull(buildingModel);
            Assert.True(GIS.Analytical.Modify.UpdateBuildingInformation(buildingModel));
            Assert.True(buildingModel.SetValue(GIS.Analytical.Enums.BuildingModelParameter.Reference, "R0", new Core.Parameter.Classes.SetValueSettings(true, false)));

            return new BuildingSolarRadiationTile(5, [new BuildingSolarRadiationTileBuilding("R0", buildingModel, 7, null)], [buildingModel]);
        }
    }
}
