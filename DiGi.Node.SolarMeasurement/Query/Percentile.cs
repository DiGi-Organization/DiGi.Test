using System;
using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets a percentile of some values by the nearest rank: always one of the values, never a number between two.
        /// </summary>
        /// <param name="values">The values to rank. The collection is not changed.</param>
        /// <param name="share">The share from 0 to 1; 1 gives the largest value.</param>
        /// <returns>The value at the nearest rank, or 0 when the collection is empty.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="share"/> is not from 0 to 1.</exception>
        public static double Percentile(IReadOnlyCollection<double> values, double share)
        {
            if (double.IsNaN(share) || share < 0 || share > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(share), share, "The share must be from 0 to 1.");
            }

            if (values.Count == 0)
            {
                return 0;
            }

            double[] values_Sorted = [.. values];
            Array.Sort(values_Sorted);
            return values_Sorted[Math.Clamp((int)Math.Ceiling(share * values_Sorted.Length) - 1, 0, values_Sorted.Length - 1)];
        }
    }
}