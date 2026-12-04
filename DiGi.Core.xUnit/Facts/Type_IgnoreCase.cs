using DiGi.Core.Enums;
using DiGi.Core.Interfaces;
using System.Globalization;

namespace DiGi.Core.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that a case-insensitive <c>Core.Query.Type(typeName, TextComparisonType, ignoreCase: true)</c> lookup
        /// does not depend on the current culture.
        /// <para>Under <c>tr-TR</c> a culture-sensitive lowercase maps <c>I</c> to the dotless <c>ı</c>, so
        /// <c>IReference</c> would fold to <c>ıreference</c> and miss a lookup typed as <c>ireference</c>.</para>
        /// </summary>
        [Fact]
        public void Type_IgnoreCase()
        {
            CultureInfo cultureInfo = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

                Assert.NotEqual("ireference", "IReference".ToLower(CultureInfo.CurrentCulture));

                Assert.Equal(typeof(IReference), Core.Query.Type("digi.core.interfaces.ireference", TextComparisonType.Equals, true));
                Assert.Equal(typeof(IReference), Core.Query.Type("DIGI.CORE.INTERFACES.IREFERENCE", TextComparisonType.Equals, true));
                Assert.Null(Core.Query.Type("digi.core.interfaces.ireference", TextComparisonType.Equals, false));
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }
    }
}
