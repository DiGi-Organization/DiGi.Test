using DiGi.Node.SolarMeasurement.Classes;
using System.Security.Cryptography;
using System.Text.Json;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets the hash of the description of a machine. It stands for the whole run: label, machine, set and build.
        /// </summary>
        /// <param name="solarMachine">The description.</param>
        /// <returns>The SHA-256, as lower-case hexadecimal digits.</returns>
        public static string SolarMachineHash(this SolarMachine solarMachine)
        {
            return System.Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(solarMachine)));
        }
    }
}
