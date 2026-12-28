using DiGi.EPW.Classes;

namespace DiGi.EPW.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that only a weather file whose header names the source IMGW may be passed on: any other source, and one that is empty or missing, is refused. Reference: DiGi.GIS.WebAPI#116.
        /// </summary>
        /// <param name="source">The source the header names.</param>
        /// <param name="expected">Whether the file may be passed on.</param>
        [Theory]
        [InlineData("IMGW", true)]
        [InlineData(" imgw ", true)]
        [InlineData("IWEC Data", false)]
        [InlineData("IMGW IWEC", false)]
        [InlineData("SRC-TMYx", false)]
        [InlineData(" ", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsRedistributable_Source(string? source, bool expected)
        {
            Location location = new("WARSZAWA", "-", "POL", source, "123750", 52.17, 20.97, 1.0, 107.0);

            Assert.Equal(expected, location.IsRedistributable());
        }

        /// <summary>
        /// Verifies that a missing header, a missing file and a file without a header are refused. Reference: DiGi.GIS.WebAPI#116.
        /// </summary>
        [Fact]
        public void IsRedistributable_Missing()
        {
            Assert.False(Query.IsRedistributable((Location?)null));
            Assert.False(Query.IsRedistributable((EPWFile?)null));
            Assert.False(new EPWFile((EPWFile?)null).IsRedistributable());
        }
    }
}
