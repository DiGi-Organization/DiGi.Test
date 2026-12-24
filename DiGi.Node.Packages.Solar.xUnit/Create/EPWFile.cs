using System.Reflection;

namespace DiGi.Node.Packages.Solar.xUnit
{
    public static partial class Create
    {
        /// <summary>
        /// Reads the IMGW Warsaw weather file of the folder <c>files</c>.
        /// </summary>
        /// <returns>The weather file.</returns>
        public static EPW.Classes.EPWFile EPWFile()
        {
            EPW.Classes.EPWFile? result = EPW.Modify.Read(Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "POL_MZ_Warszawa-Chopina.Intl.AP.123750_IMGW.epw")!);
            Assert.NotNull(result);
            return result;
        }
    }
}
