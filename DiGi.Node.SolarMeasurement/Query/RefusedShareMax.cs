using System;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets the largest share of refused buildings that a measurement still allows, with 95 % confidence (the one-sided bound of Clopper and Pearson): with a larger share, so few refused buildings would be found in less than 1 of 20 measurements.
        /// <para>It takes the buildings as independent. Buildings of one tile are not quite, so the true bound is wider.</para>
        /// </summary>
        /// <param name="count">The number of measured buildings.</param>
        /// <param name="count_Refused">The number of refused ones among them.</param>
        /// <returns>The share from 0 to 1; 1 when nothing was measured.</returns>
        public static double RefusedShareMax(int count, int count_Refused)
        {
            if (count_Refused >= count)
            {
                return 1;
            }

            double share_Min = 0;
            double share_Max = 1;
            for (int i = 0; i < 60; i++)
            {
                double share = (share_Min + share_Max) / 2;

                // The probability of at most that many refused buildings, added up in logarithms because its terms can be too small for a double.
                double logarithm = count * Math.Log(1 - share);
                double probability = Math.Exp(logarithm);
                for (int j = 1; j <= count_Refused; j++)
                {
                    logarithm += Math.Log((count - j + 1) / (double)j * share / (1 - share));
                    probability += Math.Exp(logarithm);
                }

                if (probability > 0.05)
                {
                    share_Min = share;
                }
                else
                {
                    share_Max = share;
                }
            }

            return share_Max;
        }
    }
}
