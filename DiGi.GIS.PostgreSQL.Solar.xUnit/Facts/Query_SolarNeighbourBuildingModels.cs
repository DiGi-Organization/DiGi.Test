using DiGi.Analytical.Building.Classes;
using DiGi.GIS.PostgreSQL.Solar.Compute;
using DiGi.Geometry.Planar.Classes;
using DiGi.GIS.Analytical.Solar;
using System.Collections.Generic;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the neighbours of a building are the models whose planar bounding box reaches its circle: just inside and just outside of it, the building itself and a repeated model left out, none at radius 0 (DiGi.GIS.PostgreSQL#186).
        /// </summary>
        [Fact]
        public void SolarNeighbourBuildingModels_Circle()
        {
            BuildingModel buildingModel = SolarFixture_Box("R", 0, 0, 10, 10, 10);
            Circle2D? circle2D = buildingModel.SolarNeighbourCircle(20);
            Assert.NotNull(circle2D);
            Assert.NotNull(circle2D.Center);

            // The west edge, in fixture metres, of a box level with the centre of the circle that only touches it.
            double x_Edge = circle2D.Center.X - SolarFixture_Origin.X + circle2D.Radius;

            BuildingModel buildingModel_Inside = SolarFixture_Box("I", x_Edge - 0.01, 0, 10, 10, 10);
            BuildingModel buildingModel_Outside = SolarFixture_Box("O", x_Edge + 0.01, 0, 10, 10, 10);

            List<(BuildingModel BuildingModel, double XMin, double YMin, double XMax, double YMax)> neighbours =
            [
                SolarFixture_Neighbour(buildingModel),
                SolarFixture_Neighbour(buildingModel_Inside),
                SolarFixture_Neighbour(buildingModel_Outside),
                SolarFixture_Neighbour(buildingModel_Inside)
            ];

            List<BuildingModel>? result = buildingModel.SolarNeighbourBuildingModels(neighbours, 20);

            Assert.NotNull(result);
            Assert.Same(buildingModel_Inside, Assert.Single(result));
            Assert.Empty(buildingModel.SolarNeighbourBuildingModels(neighbours, 0)!);
            Assert.Empty(buildingModel.SolarNeighbourBuildingModels(null, 20)!);
            Assert.Null(((BuildingModel?)null).SolarNeighbourBuildingModels(neighbours, 20));
        }
    }
}
