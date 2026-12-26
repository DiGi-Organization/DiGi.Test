using DiGi.Node.SolarMeasurement.Classes;
using DiGi.Node.WebAPI.Classes;
using System;
using System.IO;
using System.Threading;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Create
    {
        /// <summary>
        /// Compares every tile of a label with the reference.
        /// </summary>
        /// <param name="directory">The folder of the measurement.</param>
        /// <param name="solarMeasurementSet">The description of the set.</param>
        /// <param name="solarMachine_Reference">The machine that is compared with.</param>
        /// <param name="solarMachine">The machine that is compared.</param>
        /// <param name="nodeSolarTolerances">The limits of today.</param>
        /// <param name="nodeSolarTolerances_Trial">The trial limits, or null.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The comparison.</returns>
        /// <exception cref="InvalidDataException">The two runs cannot be compared, or the reference has not solved every tile.</exception>
        public static Classes.SolarLabelComparison SolarLabelComparison(string directory, SolarMeasurementSet solarMeasurementSet, SolarMachine solarMachine_Reference, SolarMachine solarMachine, NodeSolarTolerances nodeSolarTolerances, NodeSolarTolerances? nodeSolarTolerances_Trial, CancellationToken cancellationToken = default)
        {
            if (string.Equals(solarMachine_Reference.Label, solarMachine.Label, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"The label {solarMachine.Label} cannot be compared with itself.");
            }

            if (solarMachine_Reference.SolarMachineDifference(solarMachine) is string text)
            {
                throw new InvalidDataException($"The label {solarMachine.Label} cannot be compared with {solarMachine_Reference.Label}: {text}.");
            }

            string machineHash_Reference = solarMachine_Reference.SolarMachineHash();
            string machineHash = solarMachine.SolarMachineHash();
            Classes.SolarLabelComparison result = new(solarMachine);
            foreach (string fileName in solarMeasurementSet.Tiles.Keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Classes.SolarTileSolve solarTileSolve_Reference = Read(solarMachine_Reference, machineHash_Reference, fileName) ?? throw new InvalidDataException($"The reference {solarMachine_Reference.Label} has not solved {fileName}. Run solve there again; it continues.");
                result.AddSolarTile(solarTileSolve_Reference, Read(solarMachine, machineHash, fileName), nodeSolarTolerances, nodeSolarTolerances_Trial);
            }

            return result;

            Classes.SolarTileSolve? Read(SolarMachine solarMachine_Tile, string machineHash_Tile, string fileName)
            {
                string path = Path.Combine(directory, Constants.FileName.Results, solarMachine_Tile.Label, fileName);
                if (!File.Exists(path))
                {
                    return null;
                }

                Classes.SolarTileSolve solarTileSolve = SolarTileSolve(path);
                return solarTileSolve.MachineHash == machineHash_Tile ? solarTileSolve : throw new InvalidDataException($"The label {solarMachine_Tile.Label} holds {fileName} of another run than its {Constants.FileName.Machine}.");
            }
        }
    }
}
