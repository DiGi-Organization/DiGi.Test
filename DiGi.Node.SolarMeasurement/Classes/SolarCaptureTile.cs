using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// One captured tile: the buildings to solve and the files that hold the models around them.
    /// </summary>
    public class SolarCaptureTile
    {
        /// <summary>
        /// Gets or sets the number of the tile in the walk of the county part.
        /// </summary>
        public required int Index { get; set; }

        /// <summary>
        /// Gets or sets the weather station of the tile.
        /// </summary>
        public required int EPWFileId { get; set; }

        /// <summary>
        /// Gets or sets the references of the buildings to solve, in solve order.
        /// </summary>
        public required List<string> References { get; set; }

        /// <summary>
        /// Gets or sets the files with the models of the buildings to solve.
        /// </summary>
        public required List<string> FileNames_Receiver { get; set; }

        /// <summary>
        /// Gets or sets the file with every model that can cast shade.
        /// </summary>
        public required string FileName_Context { get; set; }
    }
}
