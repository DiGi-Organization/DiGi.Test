using System.Text.Json.Nodes;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests <see cref="Query.Operation(JsonObject?, string?, string?)"/> on a request body whose filter shape sits four references deep (body → <c>FilterGroup</c> → <c>FilterCondition</c> → <c>FilterOperator</c>), as the GIS filter endpoints do.
        /// <para>On 2026-11-22 the description stopped two references deep, so <c>FilterCondition</c> stayed a bare <c>$ref</c>; the model guessed <c>"Operator"</c> for <c>"filterOperator"</c> and reported a wrong count. Every schema must now be expanded the first time it appears and named by its <c>title</c>; a repeat or a self-reference (<c>FilterGroup.filterGroups</c>) stays a <c>$ref</c> to that title, so the description stays finite and short.</para>
        /// </summary>
        [Fact]
        public void Operation_NestedSchemas()
        {
            JsonObject? swagger = JsonNode.Parse(
                """
                {
                  "paths": {
                    "/gis/buildingdata/count": {
                      "post": {
                        "requestBody": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/CountParameter" } } } },
                        "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/FilterGroup" } } } } }
                      }
                    }
                  },
                  "components": {
                    "schemas": {
                      "CountParameter": { "type": "object", "properties": { "AdministrativeAreal2DId": { "type": "integer" }, "FilterGroup": { "$ref": "#/components/schemas/FilterGroup" } } },
                      "FilterGroup": { "type": "object", "properties": { "logicalOperator": { "$ref": "#/components/schemas/FilterLogicalOperator" }, "filterConditions": { "type": "array", "items": { "$ref": "#/components/schemas/FilterCondition" } }, "filterGroups": { "type": "array", "items": { "$ref": "#/components/schemas/FilterGroup" } } } },
                      "FilterCondition": { "required": [ "columnUniqueId", "filterOperator" ], "type": "object", "properties": { "columnUniqueId": { "type": "string" }, "filterOperator": { "$ref": "#/components/schemas/FilterOperator" }, "value": { "example": 5 } } },
                      "FilterOperator": { "enum": [ "Equals", "GreaterThan" ], "type": "string" },
                      "FilterLogicalOperator": { "enum": [ "And", "Or" ], "type": "string" }
                    }
                  }
                }
                """) as JsonObject;

            JsonObject? operation = swagger.Operation("POST", "/gis/buildingdata/count");
            Assert.NotNull(operation);

            JsonNode? jsonNode_Body = operation["requestBody"]?["content"]?["application/json"]?["schema"];
            Assert.Equal("CountParameter", jsonNode_Body?["title"]?.GetValue<string>());

            JsonNode? jsonNode_FilterGroup = jsonNode_Body?["properties"]?["FilterGroup"];
            Assert.Equal("FilterGroup", jsonNode_FilterGroup?["title"]?.GetValue<string>());

            JsonNode? jsonNode_FilterCondition = jsonNode_FilterGroup?["properties"]?["filterConditions"]?["items"];
            Assert.Equal("FilterCondition", jsonNode_FilterCondition?["title"]?.GetValue<string>());
            Assert.Equal("GreaterThan", jsonNode_FilterCondition?["properties"]?["filterOperator"]?["enum"]?[1]?.GetValue<string>());
            Assert.Null(jsonNode_FilterCondition?["properties"]?["value"]?["example"]);

            // A self-reference and a repeat stay references to the schema already expanded under that title.
            Assert.Equal("#/components/schemas/FilterGroup", jsonNode_FilterGroup?["properties"]?["filterGroups"]?["items"]?["$ref"]?.GetValue<string>());
            Assert.Equal("#/components/schemas/FilterGroup", operation["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]?.GetValue<string>());
        }
    }
}
