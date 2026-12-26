using DiGi.Node.SolarMeasurement.Classes;
using System;
using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Adds the difference of two values to those of its quantity.
        /// </summary>
        /// <param name="quantities">The differences by the name of the quantity.</param>
        /// <param name="quantity">The name of the quantity.</param>
        /// <param name="value_Reference">The value of the machine that is compared with.</param>
        /// <param name="value">The value of the machine that is compared.</param>
        /// <param name="isJump">Whether the values belong to a surface or building with a jump, which would hide the rounding noise near zero.</param>
        public static void AddDifference(this Dictionary<string, SolarQuantityDifferences> quantities, string quantity, double value_Reference, double value, bool isJump)
        {
            if (!quantities.TryGetValue(quantity, out SolarQuantityDifferences? solarQuantityDifferences))
            {
                quantities[quantity] = solarQuantityDifferences = new SolarQuantityDifferences();
            }

            double difference = Math.Abs(value - value_Reference);
            double magnitude = Math.Max(Math.Abs(value), Math.Abs(value_Reference));
            solarQuantityDifferences.Absolute.Add(difference);
            solarQuantityDifferences.Relative.Add(difference == 0 ? 0 : difference / magnitude);

            // Over all values the largest absolute difference would grow with the values, until it hides real jumps.
            if (!isJump && magnitude < Constants.Measurement.SmallValue)
            {
                solarQuantityDifferences.Count_Small++;
                solarQuantityDifferences.NearZero = Math.Max(solarQuantityDifferences.NearZero, difference);
            }
        }
    }
}
