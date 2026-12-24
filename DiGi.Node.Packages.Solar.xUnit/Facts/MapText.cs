using DiGi.GIS.Classes;
using DiGi.GIS.Enums;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.Runtime.Testing.Classes;
using System.Globalization;
using System.Linq;

namespace DiGi.Node.Packages.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the map: one line for each building at its largest radius, the energy over the area, the same text in every culture, and that a building without a value or with a reference that breaks the file is left out (DiGi.Node#14).
        /// </summary>
        [Fact]
        public void MapText_OneLinePerBuilding()
        {
            BuildingSolarRadiationTileResult buildingSolarRadiationTileResult = new(5, [Result("A", 100, (10, 1000), (30, 5000.5)), Result("A", 0, (10, 9000)), Result("B", 50, (4, 0)), Result("C", 0), Result("D", 0, (0, 5)), Result("E,1", 0, (1, 1)), Result(null, 0, (1, 1))], 7, 0, 0, 0, 0, null);

            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
                Assert.Equal("countyId,reference,annualIrradiation\n5,A,150.0125\n5,B,0\n", buildingSolarRadiationTileResult.MapText());
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }

            NodeStepTestMap? nodeStepTestMap = Node.Runtime.Testing.Create.NodeStepTestMap(buildingSolarRadiationTileResult.MapText());
            Assert.Equal(PackageJson()["Map"]!["Values"]!.AsArray().Select(x => (string?)x!["Column"]), nodeStepTestMap!.Columns);
            Assert.Equal("countyId,reference,annualIrradiation\n", new BuildingSolarRadiationTileResult(5, null, 0, 0, 0, 0, 0, null).MapText());
            Assert.Null(((BuildingSolarRadiationTileResult?)null).MapText());

            static BuildingSolarRadiationResult Result(string? reference, double radius, params (double Area, double Energy)[] surfaces)
            {
                return new BuildingSolarRadiationResult(reference, 5, 1, radius, 1, WeatherSourceType.EPW, "7", null, null, null, null, surfaces.Select(x => new SurfaceSolarRadiation(null, x.Area, null, 1, 1, 0, 0, 0, 0, 0, x.Energy, null)));
            }
        }
    }
}
