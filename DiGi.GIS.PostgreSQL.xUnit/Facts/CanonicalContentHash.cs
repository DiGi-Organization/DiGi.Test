using System.Globalization;
using System.Text.Json.Nodes;

namespace DiGi.GIS.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the order in which an object's keys are written does not change the hash, at the root and below it, while the order of an array does.
        /// <para>PostgreSQL jsonb reorders keys, so an object read back from a column must hash as the object that was written to it (DiGi.GIS.PostgreSQL#186).</para>
        /// </summary>
        [Fact]
        public void CanonicalContentHash_KeyOrder()
        {
            string? contentHash = JsonNode.Parse("{\"a\":1,\"bb\":{\"c\":\"x\",\"d\":[1,2]},\"e\":null,\"f\":true}").CanonicalContentHash();

            Assert.NotNull(contentHash);
            Assert.Matches("^[0-9a-f]{64}$", contentHash);
            Assert.Equal(contentHash, JsonNode.Parse("{\"f\":true,\"e\":null,\"bb\":{\"d\":[1,2],\"c\":\"x\"},\"a\":1}").CanonicalContentHash());
            Assert.NotEqual(contentHash, JsonNode.Parse("{\"a\":1,\"bb\":{\"c\":\"x\",\"d\":[2,1]},\"e\":null,\"f\":true}").CanonicalContentHash());
        }

        /// <summary>
        /// Tests that one number written in different ways hashes the same, under the invariant culture and under pl-PL.
        /// <para>PostgreSQL jsonb rewrites the exponent form of a number and drops the sign of a negative zero.</para>
        /// </summary>
        [Fact]
        public void CanonicalContentHash_NumberForm()
        {
            (string, string)[] pairs =
            [
                ("{\"v\":1E-06}", "{\"v\":0.000001}"),
                ("{\"v\":1E+16}", "{\"v\":10000000000000000}"),
                ("{\"v\":-0}", "{\"v\":0}"),
                ("{\"v\":-0.0}", "{\"v\":0}"),
                ("{\"v\":1.50}", "{\"v\":1.5}"),
                ("{\"v\":1.0}", "{\"v\":1}")
            ];

            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                foreach (CultureInfo cultureInfo_Test in new CultureInfo[] { CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("pl-PL") })
                {
                    CultureInfo.CurrentCulture = cultureInfo_Test;

                    foreach ((string json_1, string json_2) in pairs)
                    {
                        Assert.Equal(JsonNode.Parse(json_1).CanonicalContentHash(), JsonNode.Parse(json_2).CanonicalContentHash());
                    }

                    Assert.NotEqual(JsonNode.Parse("{\"v\":1.5}").CanonicalContentHash(), JsonNode.Parse("{\"v\":15}").CanonicalContentHash());
                    Assert.NotEqual(JsonNode.Parse("{\"v\":1}").CanonicalContentHash(), JsonNode.Parse("{\"v\":\"1\"}").CanonicalContentHash());
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }

        /// <summary>
        /// Tests that an object built in code, whose values are held as CLR values, hashes as the same object parsed from its own text, and that a null node has no hash.
        /// </summary>
        [Fact]
        public void CanonicalContentHash_BuiltAndParsed()
        {
            JsonObject jsonObject = new()
            {
                ["int"] = 5,
                ["long"] = 7L,
                ["ushort"] = (ushort)3,
                ["double"] = 0.1,
                ["bool"] = false,
                ["string"] = "zażółć \"x\"",
                ["guid"] = new System.Guid("70680df7-1751-442f-8788-7b6d3cb449d2"),
                ["null"] = null,
                ["array"] = new JsonArray(1.25, "a", null)
            };

            Assert.Equal(jsonObject.CanonicalContentHash(), JsonNode.Parse(jsonObject.ToJsonString()).CanonicalContentHash());
            Assert.Null(((JsonNode?)null).CanonicalContentHash());
        }
    }
}
