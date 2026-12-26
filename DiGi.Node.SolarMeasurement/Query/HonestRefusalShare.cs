using DiGi.Node.WebAPI;
using DiGi.Node.WebAPI.Classes;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets how often the server's check would refuse an honest machine, by drawing random samples of its buildings.
        /// <para>It is drawn and not calculated from the share of refused buildings, because the percentile limits are taken over all values of a sample.</para>
        /// </summary>
        /// <param name="nodeSolarComparisons">The comparisons of the buildings of the machine.</param>
        /// <param name="nodeSolarTolerances">The limits.</param>
        /// <param name="sampleCount">The number of buildings in a sample.</param>
        /// <returns>The share of refused samples from 0 to 1, or null when there are fewer buildings than a sample needs.</returns>
        public static double? HonestRefusalShare(IEnumerable<NodeSolarComparison> nodeSolarComparisons, NodeSolarTolerances nodeSolarTolerances, int sampleCount)
        {
            NodeSolarComparison[] values = [.. nodeSolarComparisons];
            if (sampleCount < 1 || values.Length < sampleCount)
            {
                return null;
            }

            Random random = new(Constants.Measurement.DrawSeed);
            int count_Refused = 0;
            for (int i = 0; i < Constants.Measurement.DrawCount; i++)
            {
                // The first places of the array become a sample in which no building comes twice.
                for (int j = 0; j < sampleCount; j++)
                {
                    int index = random.Next(j, values.Length);
                    (values[j], values[index]) = (values[index], values[j]);
                }

                if (Create.NodeSolarComparison(values.Take(sampleCount)).IsNodeSolarDisagreement(nodeSolarTolerances))
                {
                    count_Refused++;
                }
            }

            return count_Refused / (double)Constants.Measurement.DrawCount;
        }
    }
}
