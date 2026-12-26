using DiGi.Node.SolarMeasurement.Classes;
using DiGi.Node.WebAPI;
using DiGi.Node.WebAPI.Classes;
using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Tells whether a machine disagrees with the reference over all its buildings: by the server's own check, or because something could not be compared.
        /// </summary>
        /// <param name="solarLabelComparison">The comparison of the label.</param>
        /// <param name="nodeSolarComparisons">Its comparisons of the buildings under the same limits.</param>
        /// <param name="nodeSolarTolerances">The limits.</param>
        /// <returns>True when they disagree.</returns>
        public static bool IsDisagreement(this SolarLabelComparison solarLabelComparison, Dictionary<string, NodeSolarComparison> nodeSolarComparisons, NodeSolarTolerances nodeSolarTolerances)
        {
            return solarLabelComparison.Gaps.Count > 0 || Create.NodeSolarComparison(nodeSolarComparisons.Values).IsNodeSolarDisagreement(nodeSolarTolerances);
        }
    }
}
