using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// What <c>CaptureSolarMeasurement.ps1</c> read (<c>capture.json</c>). The file names are relative to its folder.
    /// </summary>
    public class SolarCapture
    {
        /// <summary>
        /// Gets or sets the county part of the buildings.
        /// </summary>
        public required int CountyId { get; set; }

        /// <summary>
        /// Gets or sets the largest neighbour radius, in m, the captured surroundings are wide enough for.
        /// </summary>
        public required double Radius_Max { get; set; }

        /// <summary>
        /// Gets or sets the captured tiles.
        /// </summary>
        public required List<SolarCaptureTile> Tiles { get; set; }
    }
}
