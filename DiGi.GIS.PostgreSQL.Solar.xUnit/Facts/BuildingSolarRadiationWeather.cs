using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.Linq;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the weather of a station survives a string round trip and <c>SerializationCheck</c>, and that the copy constructor copies every member and holds its own file.
        /// </summary>
        [Fact]
        public void BuildingSolarRadiationWeather_Serialization()
        {
            BuildingSolarRadiationWeather buildingSolarRadiationWeather = new(7, SolarFixture_EPWFile());

            BuildingSolarRadiationWeather? buildingSolarRadiationWeather_Json = Core.Convert.ToDiGi<BuildingSolarRadiationWeather>(Core.Convert.ToSystem_String(buildingSolarRadiationWeather))?.FirstOrDefault();
            Assert.NotNull(buildingSolarRadiationWeather_Json);
            Assert.Equal(7, buildingSolarRadiationWeather_Json.EPWFileId);
            Assert.NotNull(buildingSolarRadiationWeather_Json.EPWFile);

            BuildingSolarRadiationWeather buildingSolarRadiationWeather_Copy = new(buildingSolarRadiationWeather);
            Assert.Equal(7, buildingSolarRadiationWeather_Copy.EPWFileId);
            Assert.NotNull(buildingSolarRadiationWeather_Copy.EPWFile);
            Assert.NotSame(buildingSolarRadiationWeather.GetEPWFile(false), buildingSolarRadiationWeather_Copy.GetEPWFile(false));

            Core.xUnit.Query.SerializationCheck(buildingSolarRadiationWeather);
            Core.xUnit.Query.SerializationCheck(new BuildingSolarRadiationWeather(8, null));
        }
    }
}
