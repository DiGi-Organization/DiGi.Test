using DiGi.EPW.Classes;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that only the source IMGW, trimmed and case-insensitive, is redistributable; IWEC, TMY-like and unknown sources are refused.
        /// </summary>
        /// <param name="source">The source named in the header of the weather file.</param>
        /// <param name="expected">The expected result of the check.</param>
        [Theory]
        [InlineData("IMGW", true)]
        [InlineData(" imgw ", true)]
        [InlineData("IWEC Data", false)]
        [InlineData("IWEC", false)]
        [InlineData("TLM2000", false)]
        [InlineData("IMGW-PIB", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsRedistributable_Source(string? source, bool expected)
        {
            EPWFile ePWFile = new(new Location(null, null, null, source, null, 0, 0, 0, 0));

            Assert.Equal(expected, Query.IsRedistributable(ePWFile));
        }

        /// <summary>
        /// Verifies that a missing weather file or a missing location of it is not redistributable.
        /// </summary>
        [Fact]
        public void IsRedistributable_Missing()
        {
            Assert.False(Query.IsRedistributable(null));
            Assert.False(Query.IsRedistributable(new EPWFile((EPWFile?)null)));
        }
    }
}