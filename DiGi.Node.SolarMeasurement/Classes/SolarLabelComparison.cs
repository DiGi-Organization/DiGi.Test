using DiGi.Node.WebAPI.Classes;
using System;
using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// Everything the comparison of one label with the reference found.
    /// </summary>
    public class SolarLabelComparison
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SolarLabelComparison"/> class.
        /// </summary>
        /// <param name="solarMachine">The machine that is compared.</param>
        public SolarLabelComparison(SolarMachine solarMachine)
        {
            SolarMachine = solarMachine;
        }

        /// <summary>
        /// Gets what the server's own comparison found under the limits of today, by the reference of the building.
        /// </summary>
        public Dictionary<string, NodeSolarComparison> Comparisons { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Gets the same under the trial limits; empty without them.
        /// </summary>
        public Dictionary<string, NodeSolarComparison> Comparisons_Trial { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Gets or sets how many results, one for each building and radius, were compared value by value.
        /// </summary>
        public long Count_Compared { get; set; }

        /// <summary>
        /// Gets what neither machine solved, for the same reason.
        /// </summary>
        public List<string> Failures_Both { get; } = [];

        /// <summary>
        /// Gets what could not be compared: something only one machine has, or a result that is not valid. Each one is a difference, and one alone makes the machines disagree.
        /// </summary>
        public List<string> Gaps { get; } = [];

        /// <summary>
        /// Gets the surfaces with a jump.
        /// </summary>
        public List<SolarJump> Jumps { get; } = [];

        /// <summary>
        /// Gets every value beyond a limit of today.
        /// </summary>
        public List<SolarOutlier> Outliers { get; } = [];

        /// <summary>
        /// Gets or sets the largest difference of a component of the normal of a surface. The server's check does not compare the normals.
        /// </summary>
        public double NormalDifference_Max { get; set; }

        /// <summary>
        /// Gets the differences by the name of the quantity. The hourly shading factors are in <see cref="StepCounts"/>.
        /// </summary>
        public Dictionary<string, SolarQuantityDifferences> Quantities { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Gets the machine that is compared.
        /// </summary>
        public SolarMachine SolarMachine { get; }

        /// <summary>
        /// Gets how many hourly shading factors differ by each number of steps of 1/255.
        /// </summary>
        public long[] StepCounts { get; } = new long[256];

        /// <summary>
        /// Gets the same for the daylight hours only: those in which some surface of the building is shaded, in either result. At night every factor is 0.
        /// </summary>
        public long[] StepCounts_Daylight { get; } = new long[256];
    }
}
