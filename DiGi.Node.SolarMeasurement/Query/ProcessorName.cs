using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Gets the name of the processor, as the processor itself gives it, with its family and model.
        /// </summary>
        /// <returns>The name, or "unknown".</returns>
        public static string ProcessorName()
        {
            string? identifier = System.Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER");
            if (!X86Base.IsSupported)
            {
                return identifier ?? "unknown";
            }

            int[] values = new int[12];
            for (int i = 0; i < 3; i++)
            {
                (values[i * 4], values[(i * 4) + 1], values[(i * 4) + 2], values[(i * 4) + 3]) = X86Base.CpuId(unchecked((int)0x80000002) + i, 0);
            }

            string name = Encoding.ASCII.GetString(MemoryMarshal.AsBytes<int>(values)).Trim('\0', ' ');
            return identifier is null ? name : $"{name} ({identifier})";
        }
    }
}
