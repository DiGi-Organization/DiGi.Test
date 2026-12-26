using DiGi.EPW.Classes;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.GIS.PostgreSQL.Solar.Enums;
using DiGi.Node.SolarMeasurement.Classes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Solves every tile of the set that has no result under the label yet, and again the ones in which a solve failed: a failure can be a passing one, such as too little memory. It can be stopped at any time and started again.
        /// </summary>
        /// <param name="directory">The folder of the measurement.</param>
        /// <param name="solarMeasurementSet">The description of the set.</param>
        /// <param name="solarMachine">The description of this machine.</param>
        /// <param name="threadCount">The number of threads, or 0 for half of the logical processors.</param>
        /// <param name="textWriter">Receives a line for every tile.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The number of failed solves, one for each building and radius.</returns>
        /// <exception cref="InvalidDataException">A file of the set is not the one its description names, or the label holds results of another machine, set or build.</exception>
        public static int Solve(string directory, SolarMeasurementSet solarMeasurementSet, SolarMachine solarMachine, int threadCount, TextWriter textWriter, CancellationToken cancellationToken = default)
        {
            string directory_Set = Path.Combine(directory, Constants.FileName.Set);
            string directory_Label = Path.Combine(directory, Constants.FileName.Results, solarMachine.Label);

            string text_Machine = JsonSerializer.Serialize(solarMachine);
            string path_Machine = Path.Combine(directory_Label, Constants.FileName.Machine);
            if (File.Exists(path_Machine) && Query.FileText(path_Machine) != text_Machine)
            {
                throw new InvalidDataException($"The label {solarMachine.Label} was solved on another machine, with another set or with another build. Use another label.");
            }

            text_Machine.WriteText(path_Machine);

            Dictionary<int, EPWFile?> ePWFiles = [];
            foreach (KeyValuePair<int, string> keyValuePair in solarMeasurementSet.EPWFiles)
            {
                ePWFiles[keyValuePair.Key] = Core.Convert.ToDiGi<EPWFile>(Read(Query.EPWFileName(keyValuePair.Key), keyValuePair.Value)) is [EPWFile ePWFile, ..] ? ePWFile : throw new InvalidDataException($"The weather file {keyValuePair.Key} cannot be read.");
            }

            BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions = new()
            {
                Radii = solarMeasurementSet.Radii,
                ReceiverCountMax = solarMeasurementSet.ReceiverCountMax,
                CasterTriangleCountMax = solarMeasurementSet.CasterTriangleCountMax,
                MaxDegreeOfParallelism = threadCount,
            };

            string machineHash = solarMachine.SolarMachineHash();
            int count_Failed = 0;
            int index = 0;
            foreach (KeyValuePair<string, string> keyValuePair in solarMeasurementSet.Tiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                index++;
                string path = Path.Combine(directory_Label, keyValuePair.Key);
                if (File.Exists(path))
                {
                    SolarTileSolve solarTileSolve_Finished = Create.SolarTileSolve(path);
                    if (solarTileSolve_Finished.MachineHash != machineHash)
                    {
                        throw new InvalidDataException($"The label {solarMachine.Label} holds {keyValuePair.Key} of another run. Use another label.");
                    }

                    if (FailedCount(solarTileSolve_Finished) == 0)
                    {
                        continue;
                    }
                }

                Stopwatch stopwatch = Stopwatch.StartNew();
                BuildingSolarRadiationTile buildingSolarRadiationTile = new(JsonNode.Parse(Read(keyValuePair.Key, keyValuePair.Value)) as JsonObject);
                SolarTileSolve solarTileSolve = buildingSolarRadiationTile.SolarTileSolve(machineHash, ePWFiles, buildingSolarRadiationSolveOptions, cancellationToken);
                solarTileSolve.WriteSolarTileSolve(path);
                count_Failed += FailedCount(solarTileSolve);

                BuildingSolarRadiationTileResult result = solarTileSolve.Result;
                textWriter.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{index}/{solarMeasurementSet.Tiles.Count} {keyValuePair.Key}: {result.SolvedCount} solved, {result.NotSolvableCount} not solvable, {result.OverCeilingCount} over the ceiling, {result.FailedCount} failed, {stopwatch.Elapsed.TotalSeconds:F1} s"));
            }

            return count_Failed;

            static int FailedCount(SolarTileSolve solarTileSolve)
            {
                return solarTileSolve.Outcomes.Count(x => x.Type is nameof(BuildingSolarRadiationSolveOutcomeType.Failed) or nameof(BuildingSolarRadiationSolveOutcomeType.Undefined));
            }

            string Read(string fileName, string hash)
            {
                string path = Path.Combine(directory_Set, fileName);
                return File.Exists(path) && Query.FileHash(path) == hash ? Query.FileText(path) : throw new InvalidDataException($"{fileName} is missing or not the file the set was made with.");
            }
        }
    }
}
