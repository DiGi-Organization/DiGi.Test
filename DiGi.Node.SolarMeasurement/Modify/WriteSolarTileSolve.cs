using DiGi.Node.SolarMeasurement.Classes;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Writes the solve of a tile.
        /// </summary>
        /// <param name="solarTileSolve">The solve.</param>
        /// <param name="path">The path of the file.</param>
        public static void WriteSolarTileSolve(this SolarTileSolve solarTileSolve, string path)
        {
            JsonObject jsonObject = new()
            {
                ["MachineHash"] = solarTileSolve.MachineHash,
                ["Outcomes"] = JsonSerializer.SerializeToNode(solarTileSolve.Outcomes),
                ["Result"] = solarTileSolve.Result.ToJsonObject(),
            };
            jsonObject.ToJsonString().WriteText(path);
        }
    }
}
