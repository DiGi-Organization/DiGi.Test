using DiGi.Node.WebAPI.Classes;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Create
    {
        private static readonly JsonSerializerOptions jsonSerializerOptions_Tolerances = new()
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };

        /// <summary>
        /// Reads trial limits from a JSON file that names every value of <see cref="NodeSolarTolerances"/>. A value left out is refused: it would be read as 0.
        /// </summary>
        /// <param name="path">The path of the file.</param>
        /// <returns>The limits.</returns>
        /// <exception cref="JsonException">A value is missing or not known.</exception>
        public static NodeSolarTolerances TrialTolerances(string path)
        {
            return JsonSerializer.Deserialize<NodeSolarTolerances>(File.ReadAllText(path), jsonSerializerOptions_Tolerances) ?? throw new InvalidDataException($"{path} is empty.");
        }
    }
}
