using DiGi.Node.SolarMeasurement.Classes;
using DiGi.Node.WebAPI.Classes;
using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Notes something that cannot be compared.
        /// <para>The server draws its samples from the results a machine sent. What a machine did not send, or sent with values that are not possible, never becomes a dispute, so only a result the server cannot confirm counts as refused.</para>
        /// </summary>
        /// <param name="solarLabelComparison">The comparison of the label.</param>
        /// <param name="reference">The reference of the building.</param>
        /// <param name="text">What is missing or not valid.</param>
        /// <param name="isDispute">Whether the machine sent a result and the reference has none that is valid.</param>
        /// <param name="isTrial">Whether trial limits are looked at too.</param>
        public static void AddGap(this SolarLabelComparison solarLabelComparison, string reference, string text, bool isDispute, bool isTrial)
        {
            solarLabelComparison.Gaps.Add($"{reference}: {text}");
            if (!isDispute)
            {
                return;
            }

            Refuse(solarLabelComparison.Comparisons);
            if (isTrial)
            {
                Refuse(solarLabelComparison.Comparisons_Trial);
            }

            void Refuse(Dictionary<string, NodeSolarComparison> nodeSolarComparisons)
            {
                if (!nodeSolarComparisons.TryGetValue(reference, out NodeSolarComparison? nodeSolarComparison))
                {
                    nodeSolarComparisons[reference] = nodeSolarComparison = new NodeSolarComparison();
                }

                nodeSolarComparison.Count_Refused++;
            }
        }
    }
}
