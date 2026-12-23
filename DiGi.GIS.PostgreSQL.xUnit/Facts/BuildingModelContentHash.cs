using DiGi.Analytical.Building.Classes;
using DiGi.Core.Parameter.Classes;
using DiGi.GIS.Analytical.Enums;
using DiGi.GIS.Classes;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that two models built from one building have one content hash although every identifier in them differs, and that the object read back from its text keeps it.
        /// <para>A rebuild that changes nothing must not read as a change (DiGi.GIS.PostgreSQL#186).</para>
        /// </summary>
        [Fact]
        public void BuildingModelContentHash_Rebuild()
        {
            JsonObject jsonObject_1 = BuildingModelJsonObject_55417();
            JsonObject jsonObject_2 = BuildingModelJsonObject_55417();

            // The guard: without the mapping of identifiers the two objects do differ.
            Assert.NotEqual(jsonObject_1.CanonicalContentHash(), jsonObject_2.CanonicalContentHash());

            string json = jsonObject_1.ToJsonString();

            string? contentHash = jsonObject_1.BuildingModelContentHash();

            Assert.NotNull(contentHash);
            Assert.Equal(contentHash, jsonObject_2.BuildingModelContentHash());
            Assert.Equal(contentHash, (JsonNode.Parse(json) as JsonObject).BuildingModelContentHash());

            // The given object is left as it was.
            Assert.Equal(json, jsonObject_1.ToJsonString());

            Assert.Null(((JsonObject?)null).BuildingModelContentHash());
        }

        /// <summary>
        /// Tests that a change of the geometry, of a parameter value or of the building information changes the content hash, and that the order of the parameters does not.
        /// </summary>
        [Fact]
        public void BuildingModelContentHash_Change()
        {
            string? contentHash = BuildingModelJsonObject_55417().BuildingModelContentHash();

            Assert.NotEqual(contentHash, BuildingModelJsonObject_55417(storeyHeight: 3.001).BuildingModelContentHash());
            Assert.NotEqual(contentHash, BuildingModelJsonObject_55417(elevation: 0.001).BuildingModelContentHash());

            BuildingModel buildingModel = BuildingModel_55417();
            Assert.True(buildingModel.SetValue(BuildingModelParameter.Source, "Another source", new SetValueSettings(true, false)));
            Assert.NotEqual(contentHash, buildingModel.ToJsonObject().BuildingModelContentHash());

            JsonObject jsonObject_Information = BuildingModelJsonObject_55417();
            jsonObject_Information["BuildingInformation"]!["Coordinates"]!["Latitude"] = 1.0;
            Assert.NotEqual(contentHash, jsonObject_Information.BuildingModelContentHash());

            BuildingModel buildingModel_Code = BuildingModel_55417();
            Assert.True(buildingModel_Code.SetValue(BuildingModelParameter.Code, "1465", new SetValueSettings(true, false)));
            JsonObject jsonObject_Order = buildingModel_Code.ToJsonObject()!;
            string? contentHash_Code = jsonObject_Order.BuildingModelContentHash();

            JsonArray jsonArray_Groups = jsonObject_Order["ParameterGroupCollection"]!["ParameterGroups"]!.AsArray();
            int count_Reversed = Reverse(jsonArray_Groups);
            foreach (JsonNode? jsonNode_Group in jsonArray_Groups)
            {
                count_Reversed += Reverse(jsonNode_Group!["Parameters"]!.AsArray());
            }

            Assert.True(count_Reversed > 0, jsonArray_Groups.ToJsonString());
            Assert.Equal(contentHash_Code, jsonObject_Order.BuildingModelContentHash());

            static int Reverse(JsonArray jsonArray)
            {
                List<JsonNode?> jsonNodes = [.. jsonArray.Reverse()];
                jsonArray.Clear();
                foreach (JsonNode? jsonNode in jsonNodes)
                {
                    jsonArray.Add(jsonNode);
                }

                return jsonNodes.Count > 1 ? 1 : 0;
            }
        }

        private static BuildingModel BuildingModel_55417(double elevation = 0, double storeyHeight = 3.0)
        {
            string path = DiGi.Core.xUnit.Query.FilePath(Assembly.GetExecutingAssembly(), "55417_38F62226_Building2D.json")!;

            Building2D building2D = Core.Convert.ToDiGi<Building2D>(File.ReadAllText(path))![0];

            BuildingModel? result = DiGi.GIS.Analytical.Create.BuildingModel(building2D, elevation, storeyHeight);
            Assert.NotNull(result);

            return result;
        }

        private static JsonObject BuildingModelJsonObject_55417(double elevation = 0, double storeyHeight = 3.0)
        {
            JsonObject? result = BuildingModel_55417(elevation, storeyHeight).ToJsonObject();
            Assert.NotNull(result);

            return result;
        }
    }
}
