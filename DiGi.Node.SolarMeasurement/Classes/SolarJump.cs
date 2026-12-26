using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// One surface whose shading factors differ by more than the allowed steps in some hours.
    /// </summary>
    public class SolarJump
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SolarJump"/> class.
        /// </summary>
        /// <param name="reference">The reference of the building.</param>
        /// <param name="radius">The neighbour radius, in m.</param>
        /// <param name="surfaceReference">The reference of the surface.</param>
        /// <param name="area">The area of the surface, in m².</param>
        /// <param name="hours">The hours of the year, from 0.</param>
        /// <param name="stepCount_Max">The largest difference, in steps of 1/255.</param>
        /// <param name="energyDifference">The difference of the annual energy of the surface, relative.</param>
        public SolarJump(string reference, double radius, string surfaceReference, double area, List<int> hours, int stepCount_Max, double energyDifference)
        {
            Reference = reference;
            Radius = radius;
            SurfaceReference = surfaceReference;
            Area = area;
            Hours = hours;
            StepCount_Max = stepCount_Max;
            EnergyDifference = energyDifference;
        }

        /// <summary>
        /// Gets the area of the surface, in m².
        /// </summary>
        public double Area { get; }

        /// <summary>
        /// Gets the difference of the annual energy of the surface, relative.
        /// </summary>
        public double EnergyDifference { get; }

        /// <summary>
        /// Gets the hours of the year, from 0.
        /// </summary>
        public List<int> Hours { get; }

        /// <summary>
        /// Gets the neighbour radius, in m.
        /// </summary>
        public double Radius { get; }

        /// <summary>
        /// Gets the reference of the building.
        /// </summary>
        public string Reference { get; }

        /// <summary>
        /// Gets the largest difference, in steps of 1/255.
        /// </summary>
        public int StepCount_Max { get; }

        /// <summary>
        /// Gets the reference of the surface.
        /// </summary>
        public string SurfaceReference { get; }
    }
}
