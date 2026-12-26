using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Create
    {
        /// <summary>
        /// Describes this machine and the code of this program.
        /// </summary>
        /// <param name="label">The name the owner gives the run.</param>
        /// <param name="isFMA3Off">Whether FMA3 was switched off before the call.</param>
        /// <param name="setHash">The hash of the description of the set, or null when none is solved.</param>
        /// <returns>The description.</returns>
        public static Classes.SolarMachine SolarMachine(string label, bool isFMA3Off, string? setHash)
        {
            string mathFingerprint = Query.MathFingerprint();
            SortedDictionary<string, string> assemblies = Query.AssemblyHashes(out List<string> assemblyNames_Missing);
            using Process process = Process.GetCurrentProcess();
            ProcessModule? processModule = process.Modules.Cast<ProcessModule>().FirstOrDefault(x => string.Equals(x.ModuleName, "ucrtbase.dll", StringComparison.OrdinalIgnoreCase));

            return new Classes.SolarMachine()
            {
                Label = label,
                Processor = Query.ProcessorName(),
                ProcessorCount = Environment.ProcessorCount,
                Features = Query.ProcessorFeatures(),
                IsFMA3Off = isFMA3Off,
                Windows = Environment.OSVersion.Version.ToString(),
                MathLibrary = processModule?.FileVersionInfo.FileVersion ?? "unknown",
                DotNet = RuntimeInformation.FrameworkDescription,
                MathFingerprint = mathFingerprint,
                SolverVersion = GIS.Analytical.Solar.Constants.Default.SolarSolverVersion,
                SetHash = setHash,
                Assemblies = assemblies,
                Assemblies_Missing = assemblyNames_Missing,
            };
        }

        /// <summary>
        /// Reads the description of the machine a label was solved on.
        /// </summary>
        /// <param name="directory">The folder of the measurement.</param>
        /// <param name="label">The label.</param>
        /// <returns>The description.</returns>
        /// <exception cref="InvalidDataException">There is none, or its folder was renamed: the tiles are found by the label.</exception>
        public static Classes.SolarMachine SolarMachine(string directory, string label)
        {
            string path = Path.Combine(directory, Constants.FileName.Results, label, Constants.FileName.Machine);
            Classes.SolarMachine? result = File.Exists(path) ? JsonSerializer.Deserialize<Classes.SolarMachine>(Query.FileText(path)) : null;
            if (result is null)
            {
                throw new InvalidDataException($"There is no {path}.");
            }

            return result.Label == label ? result : throw new InvalidDataException($"The folder {label} holds the label {result.Label}. Give it that name again, and solve with another label for each machine.");
        }
    }
}
