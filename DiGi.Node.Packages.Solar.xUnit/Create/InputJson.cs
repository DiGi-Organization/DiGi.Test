using DiGi.Core.Interfaces;

namespace DiGi.Node.Packages.Solar.xUnit
{
    public static partial class Create
    {
        /// <summary>
        /// Makes the content of an input of the step as it lies on the machine, so that the facts of the tray can start the package without knowing its types.
        /// </summary>
        /// <param name="name">The name of the input: <c>tile</c> or <c>weather</c>.</param>
        /// <returns>The JSON text.</returns>
        public static string InputJson(string name)
        {
            ISerializableObject serializableObject = name == "tile" ? BuildingSolarRadiationTile() : EPWFile();
            return Core.Convert.ToSystem_String(new ISerializableObject[] { serializableObject })!;
        }
    }
}
