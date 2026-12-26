namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// One value beyond a limit of the server's check.
    /// </summary>
    public class SolarOutlier
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SolarOutlier"/> class.
        /// </summary>
        /// <param name="reference">The reference of the building.</param>
        /// <param name="radius">The neighbour radius, in m.</param>
        /// <param name="surfaceReference">The reference of the surface, or null for a value of the whole building.</param>
        /// <param name="quantity">The name of the quantity.</param>
        /// <param name="hour">The hour of the year, from 0, or null for a value of the whole year.</param>
        /// <param name="value_Reference">The value of the machine that is compared with.</param>
        /// <param name="value">The value of the machine that is compared.</param>
        public SolarOutlier(string reference, double radius, string? surfaceReference, string quantity, int? hour, double value_Reference, double value)
        {
            Reference = reference;
            Radius = radius;
            SurfaceReference = surfaceReference;
            Quantity = quantity;
            Hour = hour;
            Value_Reference = value_Reference;
            Value = value;
        }

        /// <summary>
        /// Gets the hour of the year, from 0, or null for a value of the whole year.
        /// </summary>
        public int? Hour { get; }

        /// <summary>
        /// Gets the name of the quantity.
        /// </summary>
        public string Quantity { get; }

        /// <summary>
        /// Gets the neighbour radius, in m.
        /// </summary>
        public double Radius { get; }

        /// <summary>
        /// Gets the reference of the building.
        /// </summary>
        public string Reference { get; }

        /// <summary>
        /// Gets the reference of the surface, or null for a value of the whole building.
        /// </summary>
        public string? SurfaceReference { get; }

        /// <summary>
        /// Gets the value of the machine that is compared.
        /// </summary>
        public double Value { get; }

        /// <summary>
        /// Gets the value of the machine that is compared with.
        /// </summary>
        public double Value_Reference { get; }
    }
}
