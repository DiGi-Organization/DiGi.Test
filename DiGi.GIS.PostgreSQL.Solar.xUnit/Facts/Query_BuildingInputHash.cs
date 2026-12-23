using DiGi.Analytical.Building.Classes;
using System.Collections.Generic;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the input hash does not depend on the order of the neighbours, changes when a neighbour inside the radius is added, removed or changed, and does not when one outside it is (DiGi.GIS.PostgreSQL#186).
        /// </summary>
        [Fact]
        public void BuildingInputHash_Neighbours()
        {
            BuildingModel buildingModel = SolarFixture_Box("R", 0, 0, 10, 10, 10);

            (BuildingModel, double, double, double, double, string?) Neighbour(BuildingModel buildingModel_Neighbour, string? contentHash)
            {
                (BuildingModel BuildingModel, double XMin, double YMin, double XMax, double YMax) = SolarFixture_Neighbour(buildingModel_Neighbour);

                return (BuildingModel, XMin, YMin, XMax, YMax, contentHash);
            }

            (BuildingModel, double, double, double, double, string?) neighbour_1 = Neighbour(SolarFixture_Box("N1", 15, 0, 10, 10, 10), "n1");
            (BuildingModel, double, double, double, double, string?) neighbour_2 = Neighbour(SolarFixture_Box("N2", 0, 15, 10, 10, 10), "n2");
            (BuildingModel, double, double, double, double, string?) neighbour_Far = Neighbour(SolarFixture_Box("F", 500, 0, 10, 10, 10), "f");
            (BuildingModel, double, double, double, double, string?) neighbour_Unknown = Neighbour(SolarFixture_Box("U", 500, 500, 10, 10, 10), null);

            string? Hash(double radius, params (BuildingModel, double, double, double, double, string?)[] neighbours)
            {
                return buildingModel.BuildingInputHash("b", neighbours, "e", radius, 1);
            }

            string? inputHash = Hash(20, neighbour_1, neighbour_2);

            Assert.NotNull(inputHash);
            Assert.Matches("^[0-9a-f]{64}$", inputHash);
            Assert.Equal(inputHash, Hash(20, neighbour_2, neighbour_1));
            Assert.Equal(inputHash, Hash(20, neighbour_1, neighbour_Far, neighbour_2, neighbour_Unknown));
            Assert.NotEqual(inputHash, Hash(20, neighbour_1));
            Assert.NotEqual(inputHash, Hash(20, neighbour_1, (neighbour_2.Item1, neighbour_2.Item2, neighbour_2.Item3, neighbour_2.Item4, neighbour_2.Item5, "n2 changed")));

            // A chosen neighbour of unknown content leaves the input unknown.
            Assert.Null(Hash(20, neighbour_1, (neighbour_2.Item1, neighbour_2.Item2, neighbour_2.Item3, neighbour_2.Item4, neighbour_2.Item5, null)));

            // At radius 0 no neighbour is an input.
            Assert.NotNull(Hash(0));
            Assert.Equal(Hash(0), Hash(0, neighbour_1, neighbour_2));
        }

        /// <summary>
        /// Tests that the building, the weather file, the radius as it is solved and the solver version each enter the input hash, and that a missing content hash gives none.
        /// </summary>
        [Fact]
        public void BuildingInputHash_Inputs()
        {
            BuildingModel buildingModel = SolarFixture_Box("R", 0, 0, 10, 10, 10);

            string? inputHash = buildingModel.BuildingInputHash("b", null, "e", 20, 1);

            Assert.NotNull(inputHash);
            Assert.Equal(inputHash, buildingModel.BuildingInputHash("b", null, "e", 20.04, 1));
            Assert.NotEqual(inputHash, buildingModel.BuildingInputHash("b changed", null, "e", 20, 1));
            Assert.NotEqual(inputHash, buildingModel.BuildingInputHash("b", null, "e changed", 20, 1));
            Assert.NotEqual(inputHash, buildingModel.BuildingInputHash("b", null, "e", 21, 1));
            Assert.NotEqual(inputHash, buildingModel.BuildingInputHash("b", null, "e", 20, 2));

            Assert.Null(buildingModel.BuildingInputHash(null, null, "e", 20, 1));
            Assert.Null(buildingModel.BuildingInputHash("b", null, null, 20, 1));
            Assert.Null(buildingModel.BuildingInputHash("b", null, "e", -1, 1));
            Assert.Null(buildingModel.BuildingInputHash("b", null, "e", double.NaN, 1));
            Assert.Null(((BuildingModel?)null).BuildingInputHash("b", null, "e", 20, 1));
        }
    }
}
