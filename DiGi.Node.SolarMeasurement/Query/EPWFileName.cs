using System.Globalization;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets the name of a weather file in the set.
        /// </summary>
        /// <param name="ePWFileId">The id of the station.</param>
        /// <returns>The name.</returns>
        public static string EPWFileName(int ePWFileId)
        {
            return string.Create(CultureInfo.InvariantCulture, $"epw_{ePWFileId}.json.gz");
        }
    }
}
