using DiGi.Node.SolarMeasurement.Classes;
using System;
using System.Linq;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Tells why the results of two runs cannot be compared: another set, another solver version, another .NET or other assemblies. Such a comparison would measure the input or the code, not the processor.
        /// </summary>
        /// <param name="solarMachine_Reference">The machine that is compared with.</param>
        /// <param name="solarMachine">The machine that is compared.</param>
        /// <returns>The reason, or null when the runs can be compared.</returns>
        public static string? SolarMachineDifference(this SolarMachine solarMachine_Reference, SolarMachine solarMachine)
        {
            if (solarMachine_Reference.SetHash is null || solarMachine_Reference.SetHash != solarMachine.SetHash)
            {
                return "it solved another set (buildings, weather or options)";
            }

            if (solarMachine_Reference.SolverVersion != solarMachine.SolverVersion)
            {
                return $"it has solver version {solarMachine.SolverVersion}, not {solarMachine_Reference.SolverVersion}";
            }

            if (solarMachine_Reference.DotNet != solarMachine.DotNet)
            {
                return $"it ran on {solarMachine.DotNet}, not {solarMachine_Reference.DotNet}; solve with the same published program";
            }

            if (solarMachine_Reference.Assemblies.Count == 0)
            {
                return "the reference does not name its assemblies";
            }

            string[] names = [.. solarMachine_Reference.Assemblies.Keys.Union(solarMachine.Assemblies.Keys, StringComparer.Ordinal)
                .Where(x => !solarMachine_Reference.Assemblies.TryGetValue(x, out string? hash_Reference) || !solarMachine.Assemblies.TryGetValue(x, out string? hash) || hash_Reference != hash)
                .Order(StringComparer.Ordinal)];
            return names.Length == 0 ? null : $"its assemblies are of another build: {string.Join(", ", names)}";
        }
    }
}
