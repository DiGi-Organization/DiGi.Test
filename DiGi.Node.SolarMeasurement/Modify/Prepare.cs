using DiGi.Analytical.Building.Classes;
using DiGi.GIS.Analytical.Enums;
using DiGi.GIS.PostgreSQL.Solar;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using DiGi.Node.SolarMeasurement.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Makes the set every machine solves from the captured files.
        /// </summary>
        /// <param name="directory">The folder of the measurement.</param>
        /// <param name="radii">The neighbour radii, in m.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The description of the set.</returns>
        /// <exception cref="InvalidDataException">A captured file is not complete.</exception>
        public static SolarMeasurementSet Prepare(string directory, IEnumerable<double> radii, CancellationToken cancellationToken = default)
        {
            string directory_Captured = Path.Combine(directory, Constants.FileName.Captured);
            string directory_Set = Path.Combine(directory, Constants.FileName.Set);
            SolarCapture solarCapture = JsonSerializer.Deserialize<SolarCapture>(Query.FileText(Path.Combine(directory_Captured, Constants.FileName.Capture))) ?? throw new InvalidDataException($"{Constants.FileName.Capture} is empty.");
            List<double> radii_Valid = radii.SolarSolveRadii() is { Count: > 0 } radii_Temp ? radii_Temp : throw new ArgumentException("No radius can be used.");

            if (radii_Valid[^1] > solarCapture.Radius_Max)
            {
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The surroundings were captured for radii up to {solarCapture.Radius_Max} m."));
            }

            BuildingSolarRadiationSolveOptions buildingSolarRadiationSolveOptions = new();
            SolarMeasurementSet result = new()
            {
                CountyId = solarCapture.CountyId,
                BuildingCount = solarCapture.Tiles.Sum(x => x.References.Count),
                Radii = radii_Valid,
                ReceiverCountMax = buildingSolarRadiationSolveOptions.ReceiverCountMax,
                CasterTriangleCountMax = buildingSolarRadiationSolveOptions.CasterTriangleCountMax,
                Tiles = new(StringComparer.Ordinal),
                EPWFiles = [],
            };

            // An older set must not lie among the new files.
            if (Directory.Exists(directory_Set))
            {
                foreach (string path in Directory.EnumerateFiles(directory_Set, "*.json*"))
                {
                    File.Delete(path);
                }
            }

            foreach (int ePWFileId in solarCapture.Tiles.Select(x => x.EPWFileId).Distinct())
            {
                string path = Path.Combine(directory_Set, Query.EPWFileName(ePWFileId));
                Query.FileText(Path.Combine(directory_Captured, string.Create(CultureInfo.InvariantCulture, $"epw_{ePWFileId}.json"))).WriteText(path);
                result.EPWFiles[ePWFileId] = Query.FileHash(path);
            }

            foreach (SolarCaptureTile solarCaptureTile in solarCapture.Tiles)
            {
                cancellationToken.ThrowIfCancellationRequested();

                Dictionary<string, BuildingModel> buildingModels = new(StringComparer.Ordinal);
                foreach (BuildingModel buildingModel in solarCaptureTile.FileNames_Receiver.SelectMany(Read))
                {
                    string? reference = buildingModel.GetValue<string>(BuildingModelParameter.Reference, new Core.Parameter.Classes.GetValueSettings(true, false));
                    if (reference is null || !buildingModels.TryAdd(reference, buildingModel))
                    {
                        throw new InvalidDataException($"Tile {solarCaptureTile.Index} holds a model without a reference, or two with the reference {reference}.");
                    }
                }

                // A building with no stored model stays in the tile without one, as on the server, and every machine then counts it as not solvable.
                BuildingSolarRadiationTile buildingSolarRadiationTile = new(solarCapture.CountyId, solarCaptureTile.References.Select(x => new BuildingSolarRadiationTileBuilding(x, buildingModels.GetValueOrDefault(x), solarCaptureTile.EPWFileId, null)), Read(solarCaptureTile.FileName_Context));
                string fileName = string.Create(CultureInfo.InvariantCulture, $"tile_{solarCaptureTile.Index:D5}.json.gz");
                string path = Path.Combine(directory_Set, fileName);
                buildingSolarRadiationTile.ToJsonObject()!.ToJsonString().WriteText(path);
                result.Tiles[fileName] = Query.FileHash(path);
            }

            // Last, so a set that was not finished has no description and cannot be solved.
            JsonSerializer.Serialize(result).WriteText(Path.Combine(directory_Set, Constants.FileName.SetDescription));
            return result;

            List<BuildingModel> Read(string fileName)
            {
                return Core.Convert.ToDiGi<BuildingModel>(Query.FileText(Path.Combine(directory_Captured, fileName))) ?? throw new InvalidDataException($"{fileName} holds no building models.");
            }
        }
    }
}
