using System.IO;
using System.Text.Json;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Create
    {
        /// <summary>
        /// Reads the description of the set.
        /// </summary>
        /// <param name="directory">The folder of the measurement.</param>
        /// <param name="setHash">The hash of the description, which stands for the whole set: it holds the hash of every file.</param>
        /// <returns>The description.</returns>
        /// <exception cref="InvalidDataException">There is none.</exception>
        public static Classes.SolarMeasurementSet SolarMeasurementSet(string directory, out string setHash)
        {
            string path = Path.Combine(directory, Constants.FileName.Set, Constants.FileName.SetDescription);
            setHash = File.Exists(path) ? Query.FileHash(path) : throw new InvalidDataException($"There is no {path}. Run prepare first.");
            return JsonSerializer.Deserialize<Classes.SolarMeasurementSet>(Query.FileText(path)) ?? throw new InvalidDataException($"{path} is empty.");
        }
    }
}
