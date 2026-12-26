using System;
using System.Runtime.InteropServices;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Modify
    {
        /// <summary>
        /// Switches FMA3 off in the maths library of Windows for this process, which imitates a processor without it. It is called before anything is calculated.
        /// </summary>
        /// <exception cref="InvalidOperationException">The library still uses it.</exception>
        public static void DisableFMA3()
        {
            if (SetFMA3(0) != 0)
            {
                throw new InvalidOperationException("FMA3 could not be switched off.");
            }

            [DllImport("ucrtbase.dll", EntryPoint = "_set_FMA3_enable", CallingConvention = CallingConvention.Cdecl)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern int SetFMA3(int flag);
        }
    }
}
