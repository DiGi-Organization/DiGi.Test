using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// The input every machine solves (<c>set.json</c>): the options that decide the results, and the hash of every file.
    /// </summary>
    public class SolarMeasurementSet
    {
        /// <summary>
        /// Gets or sets the county part of the buildings.
        /// </summary>
        public required int CountyId { get; set; }

        /// <summary>
        /// Gets or sets the number of buildings in all tiles.
        /// </summary>
        public required int BuildingCount { get; set; }

        /// <summary>
        /// Gets or sets the neighbour radii, in m.
        /// </summary>
        public required List<double> Radii { get; set; }

        /// <summary>
        /// Gets or sets the largest number of receiving surfaces of a building that is solved.
        /// </summary>
        public required int ReceiverCountMax { get; set; }

        /// <summary>
        /// Gets or sets the largest number of shading triangles a building is solved against.
        /// </summary>
        public required int CasterTriangleCountMax { get; set; }

        /// <summary>
        /// Gets or sets the SHA-256 of each tile by its file name.
        /// </summary>
        public required SortedDictionary<string, string> Tiles { get; set; }

        /// <summary>
        /// Gets or sets the SHA-256 of each weather file by the id of its station.
        /// </summary>
        public required SortedDictionary<int, string> EPWFiles { get; set; }
    }
}
