using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// The differences of one quantity between two machines, one entry for every value.
    /// </summary>
    public class SolarQuantityDifferences
    {
        /// <summary>
        /// Gets the absolute differences.
        /// </summary>
        public List<double> Absolute { get; } = [];

        /// <summary>
        /// Gets the differences relative to the larger value; 0 for equal values.
        /// </summary>
        public List<double> Relative { get; } = [];

        /// <summary>
        /// Gets or sets how many small values were looked at for <see cref="NearZero"/>.
        /// </summary>
        public long Count_Small { get; set; }

        /// <summary>
        /// Gets or sets the largest absolute difference among the small values that no jump explains. It means nothing while <see cref="Count_Small"/> is 0.
        /// </summary>
        public double NearZero { get; set; }
    }
}
