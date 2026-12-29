using DiGi.GIS.PostgreSQL.Solar.Classes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that nothing <c>DiGi.GIS.PostgreSQL.Solar.Compute</c> references, directly or through another library, is a database or image library (DiGi.GIS.PostgreSQL#192).
        /// </summary>
        [Fact]
        public void Compute_AssemblyClosure()
        {
            Assembly assembly = typeof(BuildingSolarRadiationTile).Assembly;
            Assert.Equal("DiGi.GIS.PostgreSQL.Solar.Compute", assembly.GetName().Name);

            HashSet<string> names = [];
            Queue<Assembly> assemblies = new([assembly]);
            while (assemblies.Count != 0)
            {
                foreach (AssemblyName assemblyName in assemblies.Dequeue().GetReferencedAssemblies())
                {
                    if (!names.Add(assemblyName.Name!))
                    {
                        continue;
                    }

                    try
                    {
                        assemblies.Enqueue(Assembly.Load(assemblyName));
                    }
                    catch (FileNotFoundException) when (!assemblyName.Name!.StartsWith("DiGi.", StringComparison.Ordinal))
                    {
                        // A package the host does not carry: its name is in the list all the same.
                    }
                }
            }

            Assert.Contains("DiGi.GIS.Analytical.Solar", names);
            Assert.DoesNotContain(names, x => x is "DiGi.GIS.PostgreSQL" or "DiGi.GIS.PostgreSQL.Solar");
            Assert.DoesNotContain(names, x => new string[] { "DiGi.PostgreSQL", "Npgsql", "Emgu.CV", "Microsoft.Data.Sqlite", "Parquet", "OsmSharp" }.Any(y => x.StartsWith(y, StringComparison.Ordinal) || x.StartsWith("DiGi." + y, StringComparison.Ordinal)));
        }
    }
}
