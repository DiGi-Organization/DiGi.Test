using DiGi.GIS.Classes;
using DiGi.Node.SolarMeasurement.Classes;
using DiGi.Node.WebAPI.Classes;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Compares the solves of one tile on two machines, building by building and radius by radius. Whatever only one of them has is noted as a gap.
        /// </summary>
        /// <param name="solarLabelComparison">The comparison of the label.</param>
        /// <param name="solarTileSolve_Reference">The solve of the machine that is compared with.</param>
        /// <param name="solarTileSolve">The solve of the machine that is compared, or null when it has none of this tile.</param>
        /// <param name="nodeSolarTolerances">The limits of today.</param>
        /// <param name="nodeSolarTolerances_Trial">The trial limits, or null.</param>
        public static void AddSolarTile(this SolarLabelComparison solarLabelComparison, SolarTileSolve solarTileSolve_Reference, SolarTileSolve? solarTileSolve, NodeSolarTolerances nodeSolarTolerances, NodeSolarTolerances? nodeSolarTolerances_Trial)
        {
            Dictionary<(string, double), SolarTileOutcome> solarTileOutcomes_Reference = Outcomes(solarTileSolve_Reference);
            Dictionary<(string, double), SolarTileOutcome> solarTileOutcomes = Outcomes(solarTileSolve);
            Dictionary<(string, double), BuildingSolarRadiationResult> buildingSolarRadiationResults_Reference = Results(solarTileSolve_Reference);
            Dictionary<(string, double), BuildingSolarRadiationResult> buildingSolarRadiationResults = Results(solarTileSolve);

            foreach ((string Reference, double Radius) key in solarTileOutcomes_Reference.Keys.Union(solarTileOutcomes.Keys).Union(buildingSolarRadiationResults_Reference.Keys).Union(buildingSolarRadiationResults.Keys))
            {
                bool isSolved_Reference = buildingSolarRadiationResults_Reference.TryGetValue(key, out BuildingSolarRadiationResult? buildingSolarRadiationResult_Reference);
                bool isSolved = buildingSolarRadiationResults.TryGetValue(key, out BuildingSolarRadiationResult? buildingSolarRadiationResult);
                if (isSolved_Reference && isSolved)
                {
                    solarLabelComparison.AddSolarDifferences(buildingSolarRadiationResult_Reference!, buildingSolarRadiationResult!, nodeSolarTolerances, nodeSolarTolerances_Trial);
                    continue;
                }

                string text_Reference = Text(solarTileOutcomes_Reference, isSolved_Reference);
                string text = Text(solarTileOutcomes, isSolved);
                if (!isSolved_Reference && !isSolved && text_Reference == text && solarTileOutcomes.ContainsKey(key))
                {
                    solarLabelComparison.Failures_Both.Add(string.Create(CultureInfo.InvariantCulture, $"{key.Reference} at {key.Radius} m: {text}"));
                    continue;
                }

                solarLabelComparison.AddGap(key.Reference, string.Create(CultureInfo.InvariantCulture, $"\"{text}\" at {key.Radius} m, and \"{text_Reference}\" on the reference"), isSolved, nodeSolarTolerances_Trial is not null);

                string Text(Dictionary<(string, double), SolarTileOutcome> outcomes, bool isSolved)
                {
                    return isSolved ? "solved" : outcomes.TryGetValue(key, out SolarTileOutcome? solarTileOutcome) ? $"{solarTileOutcome.Type}, {solarTileOutcome.Reason ?? "no reason given"}" : "missing";
                }
            }

            static Dictionary<(string, double), SolarTileOutcome> Outcomes(SolarTileSolve? solarTileSolve)
            {
                return (solarTileSolve?.Outcomes ?? []).ToDictionary(x => (x.Reference, x.Radius));
            }

            static Dictionary<(string, double), BuildingSolarRadiationResult> Results(SolarTileSolve? solarTileSolve)
            {
                return (solarTileSolve?.Result.GetBuildingSolarRadiationResults(false) ?? []).ToDictionary(x => (x.Reference ?? string.Empty, x.Radius));
            }
        }
    }
}
