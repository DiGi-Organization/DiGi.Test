using System;
using System.Security.Cryptography;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets a fingerprint of the maths functions of this machine: a hash of five of them over a million arguments.
        /// <para>.NET leaves these functions to Windows, which chooses their code by the features of the processor.</para>
        /// </summary>
        /// <returns>The first twelve digits of the hash.</returns>
        public static string MathFingerprint()
        {
            const int count = 1_000_000;
            Random random = new(1);
            double[] values = new double[count * 5];
            for (int i = 0; i < count; i++)
            {
                double value = (random.NextDouble() - 0.5) * 20;
                values[i * 5] = Math.Sin(value);
                values[(i * 5) + 1] = Math.Cos(value);
                values[(i * 5) + 2] = Math.Tan(value);
                values[(i * 5) + 3] = Math.Atan2(value, 1.7);
                values[(i * 5) + 4] = Math.Acos(value / 20);
            }

            return System.Convert.ToHexString(SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes<double>(values)))[..12];
        }
    }
}
