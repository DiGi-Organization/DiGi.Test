using System;
using System.Collections.Generic;

namespace DiGi.Node.SolarMeasurement.Classes
{
    /// <summary>
    /// What can decide the result of a machine (<c>machine.json</c>). It holds no name of the machine and none of its user.
    /// </summary>
    public class SolarMachine
    {
        /// <summary>
        /// Gets or sets the name the owner gave the run.
        /// </summary>
        public required string Label { get; set; }

        /// <summary>
        /// Gets or sets the name of the processor.
        /// </summary>
        public required string Processor { get; set; }

        /// <summary>
        /// Gets or sets the number of logical processors.
        /// </summary>
        public required int ProcessorCount { get; set; }

        /// <summary>
        /// Gets or sets the instruction sets .NET uses on the processor.
        /// </summary>
        public required List<string> Features { get; set; }

        /// <summary>
        /// Gets or sets whether FMA3 was switched off in the maths library of Windows for this run.
        /// </summary>
        public required bool IsFMA3Off { get; set; }

        /// <summary>
        /// Gets or sets the version of Windows.
        /// </summary>
        public required string Windows { get; set; }

        /// <summary>
        /// Gets or sets the version of the maths library of Windows.
        /// </summary>
        public required string MathLibrary { get; set; }

        /// <summary>
        /// Gets or sets the version of .NET.
        /// </summary>
        public required string DotNet { get; set; }

        /// <summary>
        /// Gets or sets the fingerprint of the maths functions. Different ones mean that results can differ; equal ones do not prove that results are equal.
        /// </summary>
        public required string MathFingerprint { get; set; }

        /// <summary>
        /// Gets or sets the version of the solver.
        /// </summary>
        public required int SolverVersion { get; set; }

        /// <summary>
        /// Gets or sets the SHA-256 of the description of the set that was solved, or null when none was.
        /// </summary>
        public required string? SetHash { get; set; }

        /// <summary>
        /// Gets or sets the SHA-256 of every assembly the program can load by its name, without .NET and without the program itself.
        /// <para>Always in the order of the character codes: read from a file it would have the order of the language, and the hash of the run would change.</para>
        /// </summary>
        public required SortedDictionary<string, string> Assemblies { get; set => field = new(value, StringComparer.Ordinal); }

        /// <summary>
        /// Gets or sets the assemblies that are referenced and cannot be loaded.
        /// </summary>
        public required List<string> Assemblies_Missing { get; set; }
    }
}
