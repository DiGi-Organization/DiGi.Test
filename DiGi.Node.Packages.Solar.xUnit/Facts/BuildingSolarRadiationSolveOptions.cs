using DiGi.GIS.PostgreSQL.Solar.Classes;
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace DiGi.Node.Packages.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies which parameters the step takes at the bounds of each, and that the schema of the package says the same, so that the server and the step never disagree (DiGi.Node#14).
        /// </summary>
        /// <param name="name">The parameter.</param>
        /// <param name="json">Its value.</param>
        /// <param name="isValid">Whether it is taken.</param>
        [Theory]
        [InlineData("countyIds", "[1]", true)]
        [InlineData("countyIds", "[]", false)]
        [InlineData("countyIds", "[1.5]", false)]
        [InlineData("countyIds", "[\"1465\"]", false)]
        [InlineData("countyIds", "1", false)]
        [InlineData("countyIds", "null", false)]
        [InlineData("radii", "[0]", true)]
        [InlineData("radii", "[500]", true)]
        [InlineData("radii", "[50.0]", true)]
        [InlineData("radii", "[501]", false)]
        [InlineData("radii", "[-1]", false)]
        [InlineData("radii", "[]", false)]
        [InlineData("skipExisting", "false", true)]
        [InlineData("skipExisting", "0", false)]
        [InlineData("tileSize", "50", true)]
        [InlineData("tileSize", "1000", true)]
        [InlineData("tileSize", "49", false)]
        [InlineData("tileSize", "1001", false)]
        [InlineData("buildingBatchSize", "10", true)]
        [InlineData("buildingBatchSize", "1000", true)]
        [InlineData("buildingBatchSize", "9", false)]
        [InlineData("buildingBatchSize", "1001", false)]
        [InlineData("buildingCountMax", "null", true)]
        [InlineData("buildingCountMax", "1", true)]
        [InlineData("buildingCountMax", "0", false)]
        [InlineData("receiverCountMax", "1", true)]
        [InlineData("receiverCountMax", "\"1\"", false)]
        [InlineData("casterTriangleCountMax", "1", true)]
        [InlineData("casterTriangleCountMax", "true", false)]
        [InlineData("maxDegreeOfParallelism", "0", true)]
        [InlineData("maxDegreeOfParallelism", "-1", false)]
        [InlineData("CommandTimeout", "30", false)]
        [InlineData("commandTimeout", "30", false)]
        public void BuildingSolarRadiationSolveOptions_Bounds(string name, string json, bool isValid)
        {
            JsonObject jsonObject = new() { ["countyIds"] = new JsonArray(1465) };
            jsonObject[name] = JsonNode.Parse(json);
            AssertValid(jsonObject.ToJsonString(), isValid);
        }

        /// <summary>
        /// Verifies the number of counties, and what is no set of parameters at all.
        /// </summary>
        [Fact]
        public void BuildingSolarRadiationSolveOptions_CountyIds()
        {
            AssertValid($"{{\"countyIds\":[{string.Join(',', new int[50])}]}}", true);
            AssertValid($"{{\"countyIds\":[{string.Join(',', new int[51])}]}}", false);
            AssertValid("{}", false);
            Assert.All(new string?[] { null, "", "[]", "{", "null" }, x => Assert.Null(Solar.Create.BuildingSolarRadiationSolveOptions(x)));
        }

        /// <summary>
        /// Verifies the defaults, that they are those of the schema, and that every value that concerns the solve arrives.
        /// </summary>
        [Fact]
        public void BuildingSolarRadiationSolveOptions_Values()
        {
            BuildingSolarRadiationSolveOptions options = Solar.Create.BuildingSolarRadiationSolveOptions("{\"countyIds\":[1]}")!;
            Assert.Equal([0, 50, 100], options.Radii!);
            Assert.Equal((100, null, 400, 32000, Environment.ProcessorCount), (options.BuildingBatchSize, options.BuildingCountMax, options.ReceiverCountMax, options.CasterTriangleCountMax, options.MaxDegreeOfParallelism));

            JsonObject jsonObject_Properties = PackageJson()["Parameters"]!["properties"]!.AsObject();
            Assert.Equal(9, jsonObject_Properties.Count);
            JsonObject jsonObject = new() { ["countyIds"] = new JsonArray(1) };
            foreach ((string name, JsonNode? jsonNode) in jsonObject_Properties)
            {
                if (name != "countyIds")
                {
                    Assert.True(jsonNode!.AsObject().ContainsKey("default"), name);
                    jsonObject[name] = jsonNode["default"]?.DeepClone();
                }
            }

            Assert.Equal(Core.Convert.ToSystem_String(options), Core.Convert.ToSystem_String(Solar.Create.BuildingSolarRadiationSolveOptions(jsonObject.ToJsonString())!));

            options = Solar.Create.BuildingSolarRadiationSolveOptions("{\"countyIds\":[1],\"radii\":[25],\"buildingBatchSize\":20,\"buildingCountMax\":3,\"receiverCountMax\":5,\"casterTriangleCountMax\":6,\"maxDegreeOfParallelism\":1}")!;
            Assert.Equal([25], options.Radii!);
            Assert.Equal((20, 3, 5, 6, 1), (options.BuildingBatchSize, options.BuildingCountMax, options.ReceiverCountMax, options.CasterTriangleCountMax, options.MaxDegreeOfParallelism));
            Assert.Equal(Environment.ProcessorCount, Solar.Create.BuildingSolarRadiationSolveOptions("{\"countyIds\":[1],\"maxDegreeOfParallelism\":100000}")!.MaxDegreeOfParallelism);

            // The worker sees only the processors the job was granted, so 0 means all of them and not half, as in the solve task of the GIS tray (DiGi.Node.Packages.Solar#1).
            Assert.Equal(Environment.ProcessorCount, Solar.Create.BuildingSolarRadiationSolveOptions("{\"countyIds\":[1],\"maxDegreeOfParallelism\":0}")!.MaxDegreeOfParallelism);
        }

        private static void AssertValid(string json, bool isValid)
        {
            Assert.Equal(isValid, Solar.Create.BuildingSolarRadiationSolveOptions(json) is not null);
            Assert.Equal(isValid, Node.Query.ParameterErrors(json, PackageJson()["Parameters"]!.ToJsonString()) is not { Count: > 0 });
        }

        private static JsonObject PackageJson()
        {
            return JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Node.Packages.Solar", "DiGi.Node.Packages.Solar", "NodePackage.json")))!.AsObject();
        }
    }
}
