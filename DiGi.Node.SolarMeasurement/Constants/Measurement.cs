namespace DiGi.Node.SolarMeasurement.Constants
{
    /// <summary>
    /// The fixed values of the evaluation.
    /// </summary>
    public static class Measurement
    {
        /// <summary>
        /// The magnitude, in the unit of the value (kWh/m², kWh or m²), below which a value counts as small when the near zero difference is looked for.
        /// </summary>
        public const double SmallValue = 1;

        /// <summary>
        /// How often a random sample is drawn to find how often an honest machine is refused.
        /// </summary>
        public const int DrawCount = 10000;

        /// <summary>
        /// The seed of the draws, so that a report can be repeated.
        /// </summary>
        public const int DrawSeed = 1;
    }
}
