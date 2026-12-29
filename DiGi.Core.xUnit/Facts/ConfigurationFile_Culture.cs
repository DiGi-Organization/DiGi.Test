using DiGi.Core.Classes;
using System.Globalization;

namespace DiGi.Core.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a case-insensitive <see cref="ConfigurationFile"/> lookup does not depend on the current
        /// culture, and that numbers are stored the same under <c>pl-PL</c>, where the decimal separator is a comma.
        /// <para>Under <c>tr-TR</c> a culture-sensitive uppercase maps <c>i</c> to the dotted <c>İ</c>, so a setting
        /// written as <c>ID</c> would not be found as <c>id</c>.</para>
        /// </summary>
        [Fact]
        public void ConfigurationFile_Culture()
        {
            CultureInfo cultureInfo = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

                ConfigurationFile configurationFile = new();
                configurationFile.Add("ID", 7);

                Assert.True(configurationFile.Contains("ID", true));
                Assert.False(configurationFile.Contains("id", true));
                Assert.True(configurationFile.Contains("id"));
                Assert.Equal(7, configurationFile.GetValue<int>("id"));

                CultureInfo.CurrentCulture = new CultureInfo("pl-PL");

                configurationFile.Add("Scale", 0.5);
                configurationFile.Add("Offset", -12);

                Assert.Equal("0.5", configurationFile.GetValue<string>("Scale"));
                Assert.Equal("-12", configurationFile.GetValue<string>("Offset"));
                Assert.Equal(0.5, configurationFile.GetValue<double>("Scale"));
                Assert.Equal(-12, configurationFile.GetValue<int>("Offset"));
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }
    }
}
