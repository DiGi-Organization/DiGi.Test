using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        private const string parameterSchema =
            """
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "type": "object",
              "required": ["countyIds"],
              "additionalProperties": false,
              "properties": {
                "countyIds": { "type": "array", "minItems": 1, "maxItems": 3, "items": { "type": "integer", "minimum": 1 } },
                "radius": { "type": "number", "minimum": 0.5, "maximum": 100 },
                "angle": { "type": "number", "exclusiveMinimum": 0, "exclusiveMaximum": 90 },
                "name": { "type": "string", "minLength": 2, "maxLength": 4 },
                "mode": { "type": "string", "enum": ["fast", "exact"] },
                "level": { "enum": [1, 2] },
                "skip": { "type": "boolean" },
                "note": { "type": ["string", "null"] },
                "options": { "type": "object", "required": ["depth"], "additionalProperties": false, "properties": { "depth": { "type": "integer" } } }
              }
            }
            """;

        /// <summary>
        /// Verifies that an input that keeps every rule of the schema has no problem, the values on the boundaries included.
        /// </summary>
        [Fact]
        public void ParameterErrors_Valid()
        {
            Assert.Empty(Query.ParameterErrors("{\"countyIds\":[1465]}", parameterSchema));
            Assert.Empty(Query.ParameterErrors("{\"countyIds\":[1,2,3.0],\"radius\":0.5,\"angle\":89.9,\"name\":\"ab\",\"mode\":\"exact\",\"level\":2.0,\"skip\":false,\"note\":null,\"options\":{\"depth\":2}}", parameterSchema));
            Assert.Empty(Query.ParameterErrors("{\"countyIds\":[1465],\"radius\":100,\"name\":\"abcd\",\"note\":\"x\"}", parameterSchema));
        }

        /// <summary>
        /// Verifies that an input or a schema that cannot be read is told apart, and that a package without a schema accepts any object.
        /// </summary>
        [Fact]
        public void ParameterErrors_Unreadable()
        {
            foreach (string? inputJson in new string?[] { null, "", "  ", "{", "{\"a\":1} x" })
            {
                Assert.Equal("The input is not valid JSON.", Assert.Single(Query.ParameterErrors(inputJson, parameterSchema)));
            }

            foreach (string inputJson in new string[] { "[]", "1", "\"a\"", "null" })
            {
                Assert.Equal("The input must be a JSON object.", Assert.Single(Query.ParameterErrors(inputJson, parameterSchema)));
                Assert.Equal("The input must be a JSON object.", Assert.Single(Query.ParameterErrors(inputJson, null)));
            }

            foreach (string? parametersJson in new string?[] { null, "", "{}" })
            {
                Assert.Empty(Query.ParameterErrors("{\"anything\":[1]}", parametersJson));
            }

            foreach (string parametersJson in new string[] { "{", "[]", "true" })
            {
                Assert.Equal("The parameter schema of the package cannot be read.", Assert.Single(Query.ParameterErrors("{}", parametersJson)));
            }
        }

        /// <summary>
        /// Verifies each rule just outside its boundary, with the sentence that names the parameter.
        /// </summary>
        /// <param name="member">The member added to an otherwise valid input.</param>
        /// <param name="expected">The expected problem.</param>
        [Theory]
        [InlineData("\"radius\":\"1\"", "radius must be a number.")]
        [InlineData("\"radius\":0.49", "radius must be at least 0.5.")]
        [InlineData("\"radius\":100.01", "radius must be at most 100.")]
        [InlineData("\"angle\":0", "angle must be more than 0.")]
        [InlineData("\"angle\":90", "angle must be less than 90.")]
        [InlineData("\"name\":\"a\"", "name must be at least 2 characters long.")]
        [InlineData("\"name\":\"abcde\"", "name must be at most 4 characters long.")]
        [InlineData("\"name\":\"\\uD83D\\uDE00\"", "name must be at least 2 characters long.")]
        [InlineData("\"name\":5", "name must be a string.")]
        [InlineData("\"mode\":\"Fast\"", "mode must be one of the allowed values.")]
        [InlineData("\"level\":3", "level must be one of the allowed values.")]
        [InlineData("\"level\":\"1\"", "level must be one of the allowed values.")]
        [InlineData("\"skip\":0", "skip must be a boolean.")]
        [InlineData("\"note\":1", "note must be a string or null.")]
        [InlineData("\"options\":[]", "options must be a JSON object.")]
        [InlineData("\"options\":{}", "options.depth is required.")]
        [InlineData("\"options\":{\"depth\":1.5}", "options.depth must be an integer.")]
        [InlineData("\"options\":{\"depth\":1,\"other\":1}", "options.other is not a parameter of this script.")]
        [InlineData("\"other\":1", "other is not a parameter of this script.")]
        public void ParameterErrors_Rules(string member, string expected)
        {
            Assert.Equal(expected, Assert.Single(Query.ParameterErrors($"{{\"countyIds\":[1465],{member}}}", parameterSchema)));
        }

        /// <summary>
        /// Verifies the array rules and that a problem inside an array names the item.
        /// </summary>
        [Fact]
        public void ParameterErrors_Arrays()
        {
            Assert.Equal("countyIds is required.", Assert.Single(Query.ParameterErrors("{}", parameterSchema)));
            Assert.Equal("countyIds must be a JSON array.", Assert.Single(Query.ParameterErrors("{\"countyIds\":1465}", parameterSchema)));
            Assert.Equal("countyIds must have at least 1 items.", Assert.Single(Query.ParameterErrors("{\"countyIds\":[]}", parameterSchema)));
            Assert.Equal("countyIds must have at most 3 items.", Assert.Single(Query.ParameterErrors("{\"countyIds\":[1,2,3,4]}", parameterSchema)));
            Assert.Equal(["countyIds[1] must be an integer.", "countyIds[2] must be at least 1."], Query.ParameterErrors("{\"countyIds\":[1,\"2\",0]}", parameterSchema));
        }

        /// <summary>
        /// Verifies that no more than twenty problems are answered, also when one value adds several at once.
        /// </summary>
        [Fact]
        public void ParameterErrors_Cap()
        {
            string members = string.Join(",", Enumerable.Range(0, 30).Select(x => $"\"p{x}\":1"));
            Assert.Equal(20, Query.ParameterErrors($"{{{members}}}", "{\"additionalProperties\":false}").Count);

            string items = string.Join(",", Enumerable.Repeat("\"x\"", 30));
            Assert.Equal(20, Query.ParameterErrors($"{{\"countyIds\":[{items}]}}", parameterSchema).Count);
        }

        /// <summary>
        /// Verifies that the numbers of the sentences are written the same way under a culture with a decimal comma.
        /// </summary>
        [Fact]
        public void ParameterErrors_Culture()
        {
            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");

                List<string> strings = Query.ParameterErrors("{\"countyIds\":[1],\"radius\":0.1}", parameterSchema);
                Assert.Equal("radius must be at least 0.5.", Assert.Single(strings));
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }
    }
}
