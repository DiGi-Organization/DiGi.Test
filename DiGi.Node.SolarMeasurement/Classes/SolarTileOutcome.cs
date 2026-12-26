namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// How the solve of one building and radius ended.
    /// </summary>
    public class SolarTileOutcome
    {
        /// <summary>
        /// Gets or sets the reference of the building.
        /// </summary>
        public required string Reference { get; set; }

        /// <summary>
        /// Gets or sets the neighbour radius, in m.
        /// </summary>
        public required double Radius { get; set; }

        /// <summary>
        /// Gets or sets how it ended: a name of <c>BuildingSolarRadiationSolveOutcomeType</c>, or <c>NotStarted</c> when the building was left out before the solve.
        /// </summary>
        public required string Type { get; set; }

        /// <summary>
        /// Gets or sets why there is no result, or null.
        /// </summary>
        public string? Reason { get; set; }
    }
}
