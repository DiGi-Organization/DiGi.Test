using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// The solve of one tile on one machine: the result, and an outcome for every building and radius, which the result alone only counts.
    /// </summary>
    public class SolarTileSolve
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SolarTileSolve"/> class.
        /// </summary>
        /// <param name="machineHash">The hash of the description of the machine that solved it.</param>
        /// <param name="solarTileOutcomes">The outcomes.</param>
        /// <param name="buildingSolarRadiationTileResult">The result.</param>
        public SolarTileSolve(string machineHash, List<SolarTileOutcome> solarTileOutcomes, BuildingSolarRadiationTileResult buildingSolarRadiationTileResult)
        {
            MachineHash = machineHash;
            Outcomes = solarTileOutcomes;
            Result = buildingSolarRadiationTileResult;
        }

        /// <summary>
        /// Gets the hash of the description of the machine that solved the tile, so that tiles of two runs cannot mix under one label.
        /// </summary>
        public string MachineHash { get; }

        /// <summary>
        /// Gets the outcomes, one for every building and radius of the tile.
        /// </summary>
        public List<SolarTileOutcome> Outcomes { get; }

        /// <summary>
        /// Gets the result.
        /// </summary>
        public BuildingSolarRadiationTileResult Result { get; }
    }
}
