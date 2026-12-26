using DiGi.Node.WebAPI.Enums;
using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Create
    {
        /// <summary>
        /// Adds the comparisons of some buildings up to that of one sample, as the server does over the buildings of a sample.
        /// </summary>
        /// <param name="nodeSolarComparisons">The comparisons of the buildings.</param>
        /// <returns>The counts of the sample, without the list of differences.</returns>
        public static WebAPI.Classes.NodeSolarComparison NodeSolarComparison(IEnumerable<WebAPI.Classes.NodeSolarComparison> nodeSolarComparisons)
        {
            WebAPI.Classes.NodeSolarComparison result = new();
            foreach (WebAPI.Classes.NodeSolarComparison nodeSolarComparison in nodeSolarComparisons)
            {
                result.Count_Refused += nodeSolarComparison.Count_Refused;
                Add(result.Counts, nodeSolarComparison.Counts);
                Add(result.Counts_Exceeded, nodeSolarComparison.Counts_Exceeded);
            }

            return result;

            static void Add(Dictionary<NodeSolarQuantity, long> counts, Dictionary<NodeSolarQuantity, long> counts_Building)
            {
                foreach (KeyValuePair<NodeSolarQuantity, long> keyValuePair in counts_Building)
                {
                    counts[keyValuePair.Key] = counts.GetValueOrDefault(keyValuePair.Key) + keyValuePair.Value;
                }
            }
        }
    }
}
