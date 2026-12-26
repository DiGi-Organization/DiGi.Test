using DiGi.GIS.Classes;
using DiGi.Node.SolarMeasurement.Classes;
using DiGi.Node.WebAPI;
using DiGi.Node.WebAPI.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Compares the results of two machines for one building and radius, and adds what it finds to the comparison of the label.
        /// <para>The verdict comes from the comparison of the server. The distribution and the jumps are counted here, because that comparison keeps only the first differences.</para>
        /// </summary>
        /// <param name="solarLabelComparison">The comparison of the label.</param>
        /// <param name="buildingSolarRadiationResult_Reference">The result of the machine that is compared with.</param>
        /// <param name="buildingSolarRadiationResult">The result of the machine that is compared.</param>
        /// <param name="nodeSolarTolerances">The limits of today.</param>
        /// <param name="nodeSolarTolerances_Trial">The trial limits, or null.</param>
        public static void AddSolarDifferences(this SolarLabelComparison solarLabelComparison, BuildingSolarRadiationResult buildingSolarRadiationResult_Reference, BuildingSolarRadiationResult buildingSolarRadiationResult, NodeSolarTolerances nodeSolarTolerances, NodeSolarTolerances? nodeSolarTolerances_Trial)
        {
            string reference = buildingSolarRadiationResult_Reference.Reference ?? string.Empty;
            double radius = buildingSolarRadiationResult_Reference.Radius;
            List<SurfaceSolarRadiation> surfaceSolarRadiations_Reference = buildingSolarRadiationResult_Reference.SurfaceSolarRadiations ?? [];
            List<SurfaceSolarRadiation> surfaceSolarRadiations = buildingSolarRadiationResult.SurfaceSolarRadiations ?? [];

            // As in the storing step, before the comparison: that one alone accepts the surfaces A, A, B against A, B, C.
            if (GapText(out bool isDispute) is string text)
            {
                solarLabelComparison.AddGap(reference, string.Create(CultureInfo.InvariantCulture, $"{text} at {radius} m"), isDispute, nodeSolarTolerances_Trial is not null);
                return;
            }

            Compare(solarLabelComparison.Comparisons, nodeSolarTolerances);
            if (nodeSolarTolerances_Trial is not null)
            {
                Compare(solarLabelComparison.Comparisons_Trial, nodeSolarTolerances_Trial);
            }

            solarLabelComparison.Count_Compared++;
            Dictionary<string, SurfaceSolarRadiation> surfaceSolarRadiations_ByReference = surfaceSolarRadiations.ToDictionary(x => x.Reference!, StringComparer.Ordinal);
            List<(SurfaceSolarRadiation Surface_Reference, SurfaceSolarRadiation Surface, byte[] ShadingFactors_Reference, byte[] ShadingFactors)> pairs = [];
            foreach (SurfaceSolarRadiation surfaceSolarRadiation_Reference in surfaceSolarRadiations_Reference)
            {
                SurfaceSolarRadiation surfaceSolarRadiation = surfaceSolarRadiations_ByReference[surfaceSolarRadiation_Reference.Reference!];
                pairs.Add((surfaceSolarRadiation_Reference, surfaceSolarRadiation, surfaceSolarRadiation_Reference.ShadingFactors!, surfaceSolarRadiation.ShadingFactors!));
            }

            bool[] isDaylight = new bool[GIS.Analytical.Solar.Constants.Default.SolarReferenceHourCount];
            foreach ((_, _, byte[] shadingFactors_Reference, byte[] shadingFactors) in pairs)
            {
                for (int i = 0; i < isDaylight.Length; i++)
                {
                    isDaylight[i] |= shadingFactors_Reference[i] != 0 || shadingFactors[i] != 0;
                }
            }

            double energy_Reference = 0;
            double energy = 0;
            bool isJump_Building = false;
            foreach ((SurfaceSolarRadiation surface_Reference, SurfaceSolarRadiation surface, byte[] shadingFactors_Reference, byte[] shadingFactors) in pairs)
            {
                List<int> hours = [];
                int stepCount_Max = 0;
                for (int i = 0; i < isDaylight.Length; i++)
                {
                    int stepCount = Math.Abs(shadingFactors[i] - shadingFactors_Reference[i]);
                    solarLabelComparison.StepCounts[stepCount]++;
                    if (isDaylight[i])
                    {
                        solarLabelComparison.StepCounts_Daylight[stepCount]++;
                    }

                    if (stepCount > nodeSolarTolerances.ShadingFactorSteps)
                    {
                        hours.Add(i);
                        stepCount_Max = Math.Max(stepCount_Max, stepCount);
                        solarLabelComparison.Outliers.Add(new SolarOutlier(reference, radius, surface.Reference, "ShadingFactor", i, shadingFactors_Reference[i] / (double)byte.MaxValue, shadingFactors[i] / (double)byte.MaxValue));
                    }
                }

                bool isJump = hours.Count > 0;
                if (isJump)
                {
                    isJump_Building = true;
                    solarLabelComparison.Jumps.Add(new SolarJump(reference, radius, surface.Reference!, surface_Reference.Area, hours, stepCount_Max, surface.Energy == surface_Reference.Energy ? 0 : Math.Abs(surface.Energy - surface_Reference.Energy) / Math.Max(surface.Energy, surface_Reference.Energy)));
                }

                Add("SkyVisibility", surface_Reference.SkyVisibility, surface.SkyVisibility, true);
                Add("GroundVisibility", surface_Reference.GroundVisibility, surface.GroundVisibility, true);
                Add("Irradiation", surface_Reference.Irradiation, surface.Irradiation, false);
                Add("IrradiationUnshaded", surface_Reference.IrradiationUnshaded, surface.IrradiationUnshaded, false);
                Add("Beam", surface_Reference.Beam, surface.Beam, false);
                Add("Diffuse", surface_Reference.Diffuse, surface.Diffuse, false);
                Add("Ground", surface_Reference.Ground, surface.Ground, false);
                Add("Energy", surface_Reference.Energy, surface.Energy, false);
                Add("Area", surface_Reference.Area, surface.Area, false);

                Geometry.Spatial.Classes.Vector3D normal_Reference = surface_Reference.Normal!;
                Geometry.Spatial.Classes.Vector3D normal = surface.Normal!;
                foreach (double difference in new double[] { normal.X - normal_Reference.X, normal.Y - normal_Reference.Y, normal.Z - normal_Reference.Z })
                {
                    solarLabelComparison.NormalDifference_Max = Math.Max(solarLabelComparison.NormalDifference_Max, Math.Abs(difference));
                }

                energy_Reference += surface_Reference.Energy;
                energy += surface.Energy;

                void Add(string quantity, double value_Reference, double value, bool isVisibility)
                {
                    solarLabelComparison.Quantities.AddDifference(quantity, value_Reference, value, isJump);
                    if (isVisibility ? Math.Abs(value - value_Reference) > nodeSolarTolerances.Visibility_Percentile : Relative(value_Reference, value) > nodeSolarTolerances.SurfaceValue_Percentile)
                    {
                        solarLabelComparison.Outliers.Add(new SolarOutlier(reference, radius, surface.Reference, quantity, null, value_Reference, value));
                    }
                }
            }

            solarLabelComparison.Quantities.AddDifference("BuildingEnergy", energy_Reference, energy, isJump_Building);
            if (Relative(energy_Reference, energy) > nodeSolarTolerances.BuildingEnergy_Maximum)
            {
                solarLabelComparison.Outliers.Add(new SolarOutlier(reference, radius, null, "BuildingEnergy", null, energy_Reference, energy));
            }

            string? GapText(out bool isDispute)
            {
                isDispute = false;
                if (buildingSolarRadiationResult.SolverVersion != buildingSolarRadiationResult_Reference.SolverVersion || buildingSolarRadiationResult.WeatherSourceId != buildingSolarRadiationResult_Reference.WeatherSourceId)
                {
                    return "another solver version or weather station";
                }

                HashSet<string> surfaceReferences_Reference = new(StringComparer.Ordinal);
                if (surfaceSolarRadiations_Reference.Count == 0 || !surfaceSolarRadiations_Reference.TrueForAll(x => x.IsNodeSolarSurfaceValid() && surfaceReferences_Reference.Add(x.Reference!)))
                {
                    isDispute = true;
                    return "the reference has a surface that is not valid or repeated, or none";
                }

                HashSet<string> surfaceReferences = new(StringComparer.Ordinal);
                if (!surfaceSolarRadiations.TrueForAll(x => x.IsNodeSolarSurfaceValid() && surfaceReferences.Add(x.Reference!)))
                {
                    return "a surface is not valid or repeated";
                }

                return surfaceReferences.SetEquals(surfaceReferences_Reference) ? null : "other surfaces";
            }

            void Compare(Dictionary<string, NodeSolarComparison> nodeSolarComparisons, NodeSolarTolerances tolerances)
            {
                if (!nodeSolarComparisons.TryGetValue(reference, out NodeSolarComparison? nodeSolarComparison))
                {
                    nodeSolarComparisons[reference] = nodeSolarComparison = new NodeSolarComparison();
                }

                nodeSolarComparison.CompareNodeSolarResults(buildingSolarRadiationResult, buildingSolarRadiationResult_Reference, tolerances);
            }

            // As the server calculates it.
            double Relative(double value_Reference, double value)
            {
                double difference = Math.Abs(value - value_Reference);
                return difference <= nodeSolarTolerances.NearZero ? 0 : difference / Math.Max(Math.Abs(value), Math.Abs(value_Reference));
            }
        }
    }
}
