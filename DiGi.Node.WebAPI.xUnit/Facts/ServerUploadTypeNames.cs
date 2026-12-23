using DiGi.Analytical.Building.Classes;
using DiGi.EPW.Classes;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the list of types a user may upload is the one the assemblies of the building model and of the weather file give now; after a new type in one of them the file <c>Resources/ServerUploadTypeNames.txt</c> takes the names this fact shows.
        /// </summary>
        [Fact]
        public void ServerUploadTypeNames_MatchAssemblies()
        {
            Dictionary<string, Assembly> assemblies = [];
            Queue<Assembly> queue = new([typeof(BuildingModel).Assembly, typeof(EPWFile).Assembly]);
            while (queue.TryDequeue(out Assembly? assembly))
            {
                if (assemblies.TryAdd(assembly.GetName().Name!, assembly))
                {
                    foreach (AssemblyName assemblyName in assembly.GetReferencedAssemblies().Where(x => x.Name!.StartsWith("DiGi.", StringComparison.Ordinal)))
                    {
                        queue.Enqueue(Assembly.Load(assemblyName));
                    }
                }
            }

            List<string> expected = DiGi.Node.Query.SerializableTypeNames(assemblies.Values)!;
            List<string> actual = Query.ServerUploadTypeNames();

            Assert.True(expected.SequenceEqual(actual), $"Missing: {string.Join(", ", expected.Except(actual))}; too many: {string.Join(", ", actual.Except(expected))}");
            Assert.Empty(Constants.ServerUpload.TypeNames.Except(actual));
        }

        /// <summary>
        /// Verifies that real building models and a real weather file pass the check of the commit as this platform writes them.
        /// </summary>
        /// <param name="fileName">The file in the files directory.</param>
        [Theory]
        [InlineData("buildingmodel_5072294.json")]
        [InlineData("BuildingModel_ValidGeometry.json")]
        [InlineData("BuildingModel_Envelope.json")]
        [InlineData("POL_MZ_Warszawa-Chopina.Intl.AP.123750_IMGW.epw")]
        public void ServerUploadTypeNames_TakeRealObjects(string fileName)
        {
            string path = Path.Combine(Core.xUnit.Query.FilesDirectory(Assembly.GetExecutingAssembly())!, fileName);
            Core.Interfaces.ISerializableObject? serializableObject = fileName.EndsWith(".epw", StringComparison.Ordinal) ? DiGi.EPW.Modify.Read(path) : Core.Convert.ToDiGi<Core.Interfaces.ISerializableObject>(File.ReadAllText(path))?.FirstOrDefault();
            Assert.NotNull(serializableObject);

            string json = Core.Convert.ToSystem_String(new List<Core.Interfaces.ISerializableObject> { serializableObject! })!;
            NodeArtifactContentResult nodeArtifactContentResult = DiGi.Node.Query.NodeArtifactContentResult(new MemoryStream(Encoding.UTF8.GetBytes(json)), NodeArtifactKind.Object, Constants.ServerUpload.TypeNames, Query.ServerUploadTypeNames());

            Assert.Null(nodeArtifactContentResult.Message);
            Assert.Equal([serializableObject!.GetType().FullName!], nodeArtifactContentResult.TypeNames);
        }
    }
}
