using DiGi.Core.Interfaces;
using DiGi.GIS.PostgreSQL.Solar.Classes;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that JSON written before the solve types moved, whose <c>_type</c> names <c>DiGi.GIS.PostgreSQL.Solar</c>, still reads as the moved types (DiGi.GIS.PostgreSQL#192).
        /// </summary>
        [MediumFact]
        public void TypeForwarders_StoredJson()
        {
            BuildingSolarRadiationTileBuilding buildingSolarRadiationTileBuilding = new("R0", SolarFixture_Box("R0", 0, 0, 10, 10, 10), 7, [50]);

            List<ISerializableObject> serializableObjects =
            [
                new BuildingSolarRadiationSolveOptions() { Radii = [0, 50] },
                new BuildingSolarRadiationTile(3, [buildingSolarRadiationTileBuilding], [SolarFixture_Box("N", 12, 0, 10, 10, 30)]),
                buildingSolarRadiationTileBuilding,
                new BuildingSolarRadiationTileResult(3, [], 1, 0, 0, 0, 0, []),
            ];

            foreach (ISerializableObject serializableObject in serializableObjects)
            {
                string json = Core.Convert.ToSystem_String(serializableObject)!;
                string json_Before = json.Replace(",DiGi.GIS.PostgreSQL.Solar.Compute\"", ",DiGi.GIS.PostgreSQL.Solar\"");
                Assert.NotEqual(json, json_Before);

                ISerializableObject? serializableObject_Before = Core.Convert.ToDiGi<ISerializableObject>(json_Before)?.FirstOrDefault();
                Assert.NotNull(serializableObject_Before);
                Assert.IsType(serializableObject.GetType(), serializableObject_Before);
                Assert.Equal(json, Core.Convert.ToSystem_String(serializableObject_Before));
            }
        }
    }
}
