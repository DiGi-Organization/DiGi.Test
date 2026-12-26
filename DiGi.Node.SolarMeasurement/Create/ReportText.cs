using DiGi.Node.SolarMeasurement.Classes;
using DiGi.Node.WebAPI;
using DiGi.Node.WebAPI.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Create
    {
        /// <summary>
        /// Writes the report of a measurement as Markdown.
        /// </summary>
        /// <param name="solarMeasurementSet">The description of the set.</param>
        /// <param name="solarMachine_Reference">The machine the others are compared with.</param>
        /// <param name="solarLabelComparisons">The comparison of each other machine.</param>
        /// <param name="nodeSolarTolerances">The limits of today.</param>
        /// <param name="nodeSolarTolerances_Trial">The trial limits, or null.</param>
        /// <returns>The text.</returns>
        public static string ReportText(SolarMeasurementSet solarMeasurementSet, SolarMachine solarMachine_Reference, IReadOnlyList<Classes.SolarLabelComparison> solarLabelComparisons, NodeSolarTolerances nodeSolarTolerances, NodeSolarTolerances? nodeSolarTolerances_Trial)
        {
            const int lineCountMax = 50;
            StringBuilder stringBuilder = new();
            Line($"# Solar results on different processors");
            Line($"");
            Line($"County part {solarMeasurementSet.CountyId}, {solarMeasurementSet.BuildingCount} buildings in {solarMeasurementSet.Tiles.Count} tiles, radii {string.Join(", ", solarMeasurementSet.Radii.Select(x => x.ToString(CultureInfo.InvariantCulture)))} m, solver version {solarMachine_Reference.SolverVersion}. Every machine is compared with **{solarMachine_Reference.Label}**.");

            Line($"");
            Line($"## Not comparable");
            foreach (Classes.SolarLabelComparison solarLabelComparison in solarLabelComparisons)
            {
                Line($"");
                Line($"**{solarLabelComparison.SolarMachine.Label}:** {solarLabelComparison.Count_Compared} results compared, {solarLabelComparison.Gaps.Count} gaps (each one is a difference), {solarLabelComparison.Failures_Both.Count} not solved on both machines for the same reason.");
                List("Gap", solarLabelComparison.Gaps);
                List("Neither", solarLabelComparison.Failures_Both);
            }

            Line($"");
            Line($"## Machines");
            Line($"");
            Line($"| Label | Processor | Threads of the processor | Features | FMA3 switched off | Windows | ucrtbase.dll | .NET | Maths fingerprint |");
            Line($"|---|---|---|---|---|---|---|---|---|");
            foreach (SolarMachine solarMachine in solarLabelComparisons.Select(x => x.SolarMachine).Prepend(solarMachine_Reference))
            {
                Line($"| {solarMachine.Label} | {solarMachine.Processor} | {solarMachine.ProcessorCount} | {string.Join(", ", solarMachine.Features)} | {(solarMachine.IsFMA3Off ? "yes" : "no")} | {solarMachine.Windows} | {solarMachine.MathLibrary} | {solarMachine.DotNet} | {solarMachine.MathFingerprint}{(solarMachine.MathFingerprint == solarMachine_Reference.MathFingerprint ? string.Empty : " (differs)")} |");
            }

            Line($"");
            Line($"A run with FMA3 switched off imitates an older processor and does not count as a processor type. Equal fingerprints do not prove equal results.");
            foreach (SolarMachine solarMachine in solarLabelComparisons.Select(x => x.SolarMachine).Prepend(solarMachine_Reference).Where(x => x.Assemblies_Missing.Count > 0))
            {
                Line($"");
                Line($"Referenced and not loadable on {solarMachine.Label}: {string.Join(", ", solarMachine.Assemblies_Missing)}.");
            }

            foreach (Classes.SolarLabelComparison solarLabelComparison in solarLabelComparisons)
            {
                Line($"");
                Line($"## {solarLabelComparison.SolarMachine.Label}");
                if (solarLabelComparison.Count_Compared == 0)
                {
                    Line($"");
                    Line($"**Nothing was compared, so this machine says nothing about the limits.**");
                }

                Line($"");
                Line($"### Verdict of the server's check");
                Verdict("The limits of today", solarLabelComparison, solarLabelComparison.Comparisons, nodeSolarTolerances);
                if (nodeSolarTolerances_Trial is not null)
                {
                    Verdict("The trial limits", solarLabelComparison, solarLabelComparison.Comparisons_Trial, nodeSolarTolerances_Trial);
                }

                Line($"");
                Line($"### Hourly shading factors");
                Line($"");
                Line($"| Steps of 1/255 | All hours | Daylight hours |");
                Line($"|---|---|---|");
                for (int i = 0; i < solarLabelComparison.StepCounts.Length; i++)
                {
                    if (i < 2 || solarLabelComparison.StepCounts[i] > 0)
                    {
                        Line($"| {i} | {Share(solarLabelComparison.StepCounts, i)} | {Share(solarLabelComparison.StepCounts_Daylight, i)} |");
                    }
                }

                Line($"");
                Line($"### Values");
                Line($"Visibilities are judged by the absolute difference, the others by the relative one. Near zero is the largest absolute difference among values below {Constants.Measurement.SmallValue} of surfaces without a jump.");
                Line($"");
                Line($"| Quantity | Values | Equal | Absolute P50 / P99 / P99.9 / max | Relative P50 / P99 / P99.9 / max | Near zero (small values) |");
                Line($"|---|---|---|---|---|---|");
                foreach (KeyValuePair<string, SolarQuantityDifferences> keyValuePair in solarLabelComparison.Quantities)
                {
                    SolarQuantityDifferences solarQuantityDifferences = keyValuePair.Value;
                    string nearZero = solarQuantityDifferences.Count_Small == 0 ? "no small values" : string.Create(CultureInfo.InvariantCulture, $"{Number(solarQuantityDifferences.NearZero)} ({solarQuantityDifferences.Count_Small})");
                    Line($"| {keyValuePair.Key} | {solarQuantityDifferences.Absolute.Count} | {solarQuantityDifferences.Absolute.Count(x => x == 0)} | {Percentiles(solarQuantityDifferences.Absolute)} | {Percentiles(solarQuantityDifferences.Relative)} | {nearZero} |");
                }

                Line($"");
                Line($"Normals of the surfaces: the largest difference of a component is {Number(solarLabelComparison.NormalDifference_Max)}. The server's check does not compare them.");
                Line($"");
                Line($"### Jumps");
                Line($"");
                Line($"Shading factors that differ by more than {nodeSolarTolerances.ShadingFactorSteps} step(s): {solarLabelComparison.Jumps.Count} cases (a surface counts once for each radius), {solarLabelComparison.Jumps.Select(x => x.SurfaceReference).Distinct(StringComparer.Ordinal).Count()} surfaces, {solarLabelComparison.Jumps.Select(x => x.Reference).Distinct(StringComparer.Ordinal).Count()} buildings, {solarLabelComparison.Jumps.Sum(x => (long)x.Hours.Count)} hours.");
                if (solarLabelComparison.Jumps.Count > 0)
                {
                    Line($"");
                    Line($"Hours with a jump by clock hour: {string.Join(", ", solarLabelComparison.Jumps.SelectMany(x => x.Hours).GroupBy(x => x % 24).OrderBy(x => x.Key).Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.Key}:00 {x.Count()}")))}.");
                    Line($"");
                    Line($"| Building | Radius | Surface | Area, m² | Hours | First and last day | Steps, max | Energy of the surface, relative |");
                    Line($"|---|---|---|---|---|---|---|---|");
                    foreach (SolarJump solarJump in solarLabelComparison.Jumps.OrderByDescending(x => x.EnergyDifference).ThenByDescending(x => x.StepCount_Max).Take(lineCountMax))
                    {
                        Line($"| {solarJump.Reference} | {solarJump.Radius} | {solarJump.SurfaceReference[(solarJump.SurfaceReference.LastIndexOf(':') + 1)..]} | {solarJump.Area:F2} | {solarJump.Hours.Count} | {(solarJump.Hours[0] / 24) + 1} to {(solarJump.Hours[^1] / 24) + 1} | {solarJump.StepCount_Max} | {Number(solarJump.EnergyDifference)} |");
                    }

                    More(solarLabelComparison.Jumps.Count);
                }
            }

            return stringBuilder.ToString();

            void Line(FormattableString formattableString)
            {
                stringBuilder.Append(formattableString.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }

            void List(string name, List<string> texts)
            {
                if (texts.Count == 0)
                {
                    return;
                }

                Line($"");
                foreach (string text in texts.Take(lineCountMax))
                {
                    Line($"- {name}: {text}");
                }

                More(texts.Count);
            }

            void More(int count)
            {
                if (count > lineCountMax)
                {
                    Line($"");
                    Line($"{count - lineCountMax} more are not listed here.");
                }
            }

            void Verdict(string name, Classes.SolarLabelComparison solarLabelComparison, Dictionary<string, NodeSolarComparison> nodeSolarComparisons, NodeSolarTolerances tolerances)
            {
                int count_Refused = nodeSolarComparisons.Values.Count(x => x.Count_Refused > 0);
                Line($"");
                if (nodeSolarComparisons.Count == 0)
                {
                    Line($"{name}: no building to judge.");
                    return;
                }

                NodeSolarComparison nodeSolarComparison = NodeSolarComparison(nodeSolarComparisons.Values);
                Line($"{name}: all {nodeSolarComparisons.Count} buildings together **{(solarLabelComparison.IsDisagreement(nodeSolarComparisons, tolerances) ? "disagree" : "agree")}**. Buildings with a value the check refuses: {count_Refused} ({count_Refused / (double)nodeSolarComparisons.Count:P2}).");
                foreach (KeyValuePair<WebAPI.Enums.NodeSolarQuantity, long> keyValuePair in nodeSolarComparison.Counts_Exceeded)
                {
                    Line($"- {keyValuePair.Key}: {keyValuePair.Value} of {nodeSolarComparison.Counts[keyValuePair.Key]} values beyond the percentile limit; {1 - tolerances.Percentile:P1} are allowed.");
                }

                if (solarLabelComparison.Gaps.Count > 0)
                {
                    Line($"- {solarLabelComparison.Gaps.Count} gaps, which alone mean \"disagree\". The table below holds only what the server would dispute.");
                }

                Line($"");
                Line($"The bound has 95 % confidence and takes the buildings as independent. Those of one tile are not quite, so the true one is wider.");
                Line($"");
                Line($"| Buildings in a sample | An honest machine is refused in | Still possible after {nodeSolarComparisons.Count} buildings |");
                Line($"|---|---|---|");
                foreach (int sampleCount in new int[] { 5, 20, 100 })
                {
                    string text = "too few buildings to draw from | ";
                    if (Query.HonestRefusalShare(nodeSolarComparisons.Values, tolerances, sampleCount) is double share)
                    {
                        double share_Max = Math.Max(share, 1 - Math.Pow(1 - Query.RefusedShareMax(nodeSolarComparisons.Count, count_Refused), sampleCount));
                        text = string.Create(CultureInfo.InvariantCulture, $"{share:P1} of the draws | up to {share_Max:P1}");
                    }

                    Line($"| {sampleCount} | {text} |");
                }
            }

            static string Share(long[] counts, int index)
            {
                long count = counts.Sum();
                return string.Create(CultureInfo.InvariantCulture, $"{counts[index]} ({(count == 0 ? 0 : counts[index] / (double)count):P4})");
            }

            static string Number(double value)
            {
                return value == 0 ? "0" : value.ToString("0.0E0", CultureInfo.InvariantCulture);
            }

            static string Percentiles(List<double> values)
            {
                return string.Join(" / ", new double[] { 0.5, 0.99, 0.999, 1 }.Select(x => Number(Query.Percentile(values, x))));
            }
        }
    }
}
