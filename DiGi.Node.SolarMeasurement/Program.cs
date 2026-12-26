using DiGi.Node.SolarMeasurement.Classes;
using DiGi.Node.WebAPI.Classes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DiGi.Node.SolarMeasurement
{
    /// <summary>
    /// Measures how far the solar results of different processors differ, for the limits of the server's check (07 §6.2, D100).
    /// </summary>
    public static class Program
    {
        private const string Usage = """
            machine [--fma3 off]
                  Shows what can decide the results of this machine. Machines with another maths fingerprint are the ones worth measuring.
            prepare [--radii 0,50,100]
                  Makes the set from the files CaptureSolarMeasurement.ps1 (DiGi.Node/Scripts) captured.
            solve --label <name> [--threads <count>] [--fma3 off]
                  Solves the set on this machine. Ctrl+C stops it, and the same command goes on where it stopped.
                  Without --threads it uses half of the logical processors.
            compare --reference <label> [--labels <label>,<label>] [--limits <file>]
                  Compares the labels with the reference and writes report.md and outliers.csv. --limits tries other limits too:
                  a JSON file with every value of NodeSolarTolerances.

            Every command takes --directory <path> for another folder than user files/Node_SolarMeasurement.
            """;

        /// <summary>
        /// Runs one command.
        /// </summary>
        /// <param name="args">The command and its options.</param>
        /// <returns>0 when it is done, 1 when it failed or was stopped, 2 when it was not understood.</returns>
        public static int Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

            string[] names = args.FirstOrDefault() switch
            {
                "machine" => ["directory", "fma3"],
                "prepare" => ["directory", "radii"],
                "solve" => ["directory", "fma3", "label", "threads"],
                "compare" => ["directory", "labels", "limits", "reference"],
                _ => [],
            };

            // An option that is not known is refused: a mistyped "--fma3" would measure something else than its label says.
            Dictionary<string, string> options = [];
            for (int i = 1; i < args.Length; i += 2)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal) || !names.Contains(args[i][2..]) || i + 1 >= args.Length || !options.TryAdd(args[i][2..], args[i + 1]))
                {
                    return NotUnderstood();
                }
            }

            bool isFMA3Off = options.TryGetValue("fma3", out string? fma3);
            int threadCount = 0;
            string? label = options.GetValueOrDefault("label");
            if (names.Length == 0
                || (isFMA3Off && fma3 != "off")
                || (options.TryGetValue("threads", out string? threads) && (!int.TryParse(threads, NumberStyles.None, CultureInfo.InvariantCulture, out threadCount) || threadCount < 1))
                || (args[0] == "solve" && (string.IsNullOrWhiteSpace(label) || !label.All(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '_')))
                || (args[0] == "compare" && !options.ContainsKey("reference")))
            {
                return NotUnderstood();
            }

            string directory = Path.GetFullPath(options.GetValueOrDefault("directory") ?? Path.Combine(AppContext.BaseDirectory, "..", "..", "user files", Constants.FileName.Directory));
            using CancellationTokenSource cancellationTokenSource = new();
            Console.CancelKeyPress += (sender, consoleCancelEventArgs) =>
            {
                consoleCancelEventArgs.Cancel = true;
                cancellationTokenSource.Cancel();
            };

            try
            {
                if (isFMA3Off)
                {
                    Modify.DisableFMA3();
                }

                switch (args[0])
                {
                    case "machine":
                        Write(Create.SolarMachine("this machine", isFMA3Off, null));
                        return 0;

                    case "prepare":
                        SolarMeasurementSet solarMeasurementSet = Modify.Prepare(directory, (options.GetValueOrDefault("radii") ?? "0,50,100").Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)), cancellationTokenSource.Token);
                        Console.WriteLine($"{solarMeasurementSet.BuildingCount} buildings in {solarMeasurementSet.Tiles.Count} tiles.");
                        return 0;

                    case "solve":
                        Solve(directory, label!, isFMA3Off, threadCount, cancellationTokenSource.Token);
                        return 0;

                    default:
                        Compare(directory, options["reference"], options.GetValueOrDefault("labels"), options.GetValueOrDefault("limits"), cancellationTokenSource.Token);
                        return 0;
                }
            }
            catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
            {
                Console.Error.WriteLine("Stopped. The same command goes on where it stopped.");
                return 1;
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException or IOException or InvalidDataException or InvalidOperationException or JsonException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(exception.Message);
                return 1;
            }

            static int NotUnderstood()
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }
        }

        private static void Solve(string directory, string label, bool isFMA3Off, int threadCount, CancellationToken cancellationToken)
        {
            using Process process = Process.GetCurrentProcess();
            process.PriorityClass = ProcessPriorityClass.BelowNormal;

            SolarMeasurementSet solarMeasurementSet = Create.SolarMeasurementSet(directory, out string setHash);
            SolarMachine solarMachine = Create.SolarMachine(label, isFMA3Off, setHash);
            Write(solarMachine);
            int count_Failed = Modify.Solve(directory, solarMeasurementSet, solarMachine, threadCount, Console.Out, cancellationToken);
            Console.WriteLine($"Every tile is solved as {label}.{(count_Failed == 0 ? string.Empty : $" {count_Failed} solves failed. The same command tries those tiles again; what fails again is left as it is.")}");
        }

        private static void Compare(string directory, string label_Reference, string? labels, string? path_Limits, CancellationToken cancellationToken)
        {
            string directory_Results = Path.Combine(directory, Constants.FileName.Results);
            SolarMeasurementSet solarMeasurementSet = Create.SolarMeasurementSet(directory, out string setHash);
            SolarMachine solarMachine_Reference = Create.SolarMachine(directory, label_Reference);
            if (solarMachine_Reference.SetHash != setHash)
            {
                throw new InvalidDataException($"The reference {label_Reference} solved another set than the one in {Constants.FileName.Set}.");
            }

            NodeSolarTolerances? nodeSolarTolerances_Trial = path_Limits is null ? null : Create.TrialTolerances(path_Limits);
            NodeSolarTolerances nodeSolarTolerances = WebAPI.Query.NodeSolarTolerances(solarMachine_Reference.SolverVersion) ?? throw new InvalidDataException($"The server has no limits for solver version {solarMachine_Reference.SolverVersion}.");

            string[] labels_Compared = labels?.Split(',') ?? [.. Directory.EnumerateDirectories(directory_Results).Select(x => Path.GetFileName(x)!).Where(x => !string.Equals(x, label_Reference, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)];
            if (labels_Compared.Length == 0)
            {
                throw new InvalidDataException($"There is no label beside {label_Reference} to compare.");
            }

            List<SolarLabelComparison> solarLabelComparisons = [.. labels_Compared.Select(x => Create.SolarLabelComparison(directory, solarMeasurementSet, solarMachine_Reference, Create.SolarMachine(directory, x), nodeSolarTolerances, nodeSolarTolerances_Trial, cancellationToken))];
            string path_Report = Path.Combine(directory, Constants.FileName.Report);
            Create.ReportText(solarMeasurementSet, solarMachine_Reference, solarLabelComparisons, nodeSolarTolerances, nodeSolarTolerances_Trial).WriteText(path_Report);
            Create.OutliersText(solarLabelComparisons).WriteText(Path.Combine(directory, Constants.FileName.Outliers));
            Console.WriteLine(path_Report);
        }

        private static void Write(SolarMachine solarMachine)
        {
            Console.WriteLine($"""
                Processor          {solarMachine.Processor}, {solarMachine.ProcessorCount} logical processors
                Features           {string.Join(", ", solarMachine.Features)}{(solarMachine.IsFMA3Off ? "; FMA3 is switched off in the maths library" : string.Empty)}
                Windows            {solarMachine.Windows}, ucrtbase.dll {solarMachine.MathLibrary}
                .NET               {solarMachine.DotNet}
                Maths fingerprint  {solarMachine.MathFingerprint}
                Solver version     {solarMachine.SolverVersion}
                Assemblies         {solarMachine.Assemblies.Count} loaded, missing: {(solarMachine.Assemblies_Missing.Count == 0 ? "none" : string.Join(", ", solarMachine.Assemblies_Missing))}
                """);
        }
    }
}
