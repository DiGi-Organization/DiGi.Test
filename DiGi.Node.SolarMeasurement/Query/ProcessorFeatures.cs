using System.Collections.Generic;
using System.Runtime.Intrinsics.X86;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets the instruction sets .NET uses on this machine, of those that change how numbers are calculated.
        /// </summary>
        /// <returns>Their names.</returns>
        public static List<string> ProcessorFeatures()
        {
            List<string> result = [];
            Add("SSE4.2", Sse42.IsSupported);
            Add("AVX", Avx.IsSupported);
            Add("AVX2", Avx2.IsSupported);
            Add("FMA3", Fma.IsSupported);
            Add("AVX-512", Avx512F.IsSupported);
            return result;

            void Add(string name, bool isSupported)
            {
                if (isSupported)
                {
                    result.Add(name);
                }
            }
        }
    }
}
