using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace DiGi.Node.SolarMeasurement
{
    public static partial class Query
    {
        /// <summary>
        /// Loads every assembly the program refers to, directly or through another one, and gets the hash of each. Two machines whose hashes differ would compare the code, not the processors.
        /// <para>The assemblies of .NET are left out: the version of .NET says the same. The program itself is left out too, because it is built again for each publish and calculates nothing.</para>
        /// </summary>
        /// <param name="assemblyNames_Missing">The names of the assemblies that cannot be loaded.</param>
        /// <returns>The SHA-256 of each file by the name of its assembly.</returns>
        public static SortedDictionary<string, string> AssemblyHashes(out List<string> assemblyNames_Missing)
        {
            // A self-contained program has .NET in its own folder, so its list of files tells which ones are .NET.
            HashSet<string> assemblyNames_DotNet = new(StringComparer.OrdinalIgnoreCase);
            foreach (string path in (AppContext.GetData("APP_CONTEXT_DEPS_FILES") as string ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(path));
                foreach (JsonProperty jsonProperty in jsonDocument.RootElement.GetProperty("targets").EnumerateObject().SelectMany(x => x.Value.EnumerateObject()))
                {
                    if (jsonProperty.Name.StartsWith("runtimepack.", StringComparison.Ordinal) && jsonProperty.Value.TryGetProperty("runtime", out JsonElement jsonElement))
                    {
                        assemblyNames_DotNet.UnionWith(jsonElement.EnumerateObject().Select(x => Path.GetFileNameWithoutExtension(x.Name)));
                    }
                }
            }

            SortedDictionary<string, string> result = new(StringComparer.Ordinal);
            SortedSet<string> assemblyNames = new(StringComparer.Ordinal);
            HashSet<string> assemblyNames_Visited = new(StringComparer.Ordinal);
            Queue<Assembly> assemblies = new([Assembly.GetEntryAssembly()!]);
            while (assemblies.TryDequeue(out Assembly? assembly))
            {
                foreach (AssemblyName assemblyName in assembly.GetReferencedAssemblies())
                {
                    if (assemblyName.Name is not string name || assemblyNames_DotNet.Contains(name) || !assemblyNames_Visited.Add(name))
                    {
                        continue;
                    }

                    Assembly assembly_Referenced;
                    try
                    {
                        assembly_Referenced = Assembly.Load(assemblyName);
                    }
                    catch (Exception exception) when (exception is IOException or BadImageFormatException)
                    {
                        assemblyNames.Add(name);
                        continue;
                    }

                    if (!assembly_Referenced.Location.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    result[name] = FileHash(assembly_Referenced.Location);
                    assemblies.Enqueue(assembly_Referenced);
                }
            }

            assemblyNames_Missing = [.. assemblyNames];
            return result;
        }
    }
}
