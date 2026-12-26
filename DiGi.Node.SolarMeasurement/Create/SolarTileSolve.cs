using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.SolarMeasurement.Classes;
using DiGi.EPW.Classes;
using DiGi.GIS.PostgreSQL.Solar;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Create
    {
        /// <summary>
        /// Reads the solve of a tile.
        /// </summary>
        /// <param name="path">The path of the file.</param>
        /// <returns>The solve.</returns>
        /// <exception cref="InvalidDataException">The file does not hold one.</exception>
        public static Classes.SolarTileSolve SolarTileSolve(string path)
        {
            JsonNode? jsonNode = JsonNode.Parse(Query.FileText(path));
            string? machineHash = jsonNode?["MachineHash"]?.GetValue<string>();
            List<SolarTileOutcome>? solarTileOutcomes = jsonNode?["Outcomes"].Deserialize<List<SolarTileOutcome>>();
            BuildingSolarRadiationTileResult? buildingSolarRadiationTileResult = jsonNode?["Result"] is JsonObject jsonObject ? new BuildingSolarRadiationTileResult(jsonObject) : null;
            if (machineHash is null || solarTileOutcomes is null || buildingSolarRadiationTileResult is null)
            {
                throw new InvalidDataException($"{path} does not hold the solve of a tile.");
            }

            return new Classes.SolarTileSolve(machineHash, solarTileOutcomes, buildingSolarRadiationTileResult);
        }

        /// <summary>
        /// Solves a tile through the entry the package and the server use.
        /// </summary>
        /// <param name="buildingSolarRadiationTile">The tile.</param>
        /// <param name="machineHash">The hash of the description of this machine.</param>
        /// <param name="ePWFiles">The weather files by the id of their station.</param>
        /// <param name="buildingSolarRadiationSolveOptions">The options.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The solve, with an outcome for every building and radius.</returns>
        /// <exception cref="InvalidDataException">The options hold no usable radius.</exception>
        public static Classes.SolarTileSolve SolarTileSolve(this BuildingSolarRadiationTile buildingSolarRadiationTile, string machineHash, IReadOnlyDictionary<int, EPWFile?> ePWFiles, BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions, CancellationToken cancellationToken = default)
        {
            Dictionary<(string Reference, double Radius), SolarTileOutcome> solarTileOutcomes = [];
            BuildingSolarRadiationTileResult buildingSolarRadiationTileResult = buildingSolarRadiationTile.BuildingSolarRadiationTileResult(ePWFiles, buildingSolarRadiationSolveOptions, Add, cancellationToken: cancellationToken) ?? throw new InvalidDataException("The set holds no usable radius.");

            // A building that cannot be prepared never becomes a job, so nothing was reported for it.
            foreach (string reference in (buildingSolarRadiationTile.GetBuildings(false) ?? []).Select(x => x.Reference ?? string.Empty))
            {
                foreach (double radius in buildingSolarRadiationSolveOptions.Radii.SolarSolveRadii() ?? [])
                {
                    solarTileOutcomes.TryAdd((reference, radius), new SolarTileOutcome() { Reference = reference, Radius = radius, Type = "NotStarted", Reason = buildingSolarRadiationTileResult.FailureSamples?.Find(x => x.StartsWith(reference, System.StringComparison.Ordinal)) });
                }
            }

            return new Classes.SolarTileSolve(machineHash, [.. solarTileOutcomes.Values], buildingSolarRadiationTileResult);

            void Add(BuildingSolarRadiationSolveOutcome buildingSolarRadiationSolveOutcome)
            {
                string reference = buildingSolarRadiationSolveOutcome.BuildingSolarRadiationSolveJob.Reference;
                double radius = buildingSolarRadiationSolveOutcome.BuildingSolarRadiationSolveJob.Radius;
                solarTileOutcomes[(reference, radius)] = new SolarTileOutcome() { Reference = reference, Radius = radius, Type = buildingSolarRadiationSolveOutcome.BuildingSolarRadiationSolveOutcomeType.ToString(), Reason = buildingSolarRadiationSolveOutcome.Reason };
            }
        }
    }
}
