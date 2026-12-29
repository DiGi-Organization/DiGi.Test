using DiGi.Core.Classes;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading;

namespace DiGi.Core.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that Query.JsonPointer builds and escapes JSON pointer tokens correctly
        /// </summary>
        [Fact]
        public void JsonPointer()
        {
            Assert.Equal("/a", Core.Query.JsonPointer("", "a"));
            Assert.Equal("/a/b~1c~0d", Core.Query.JsonPointer("/a", "b/c~d"));
            Assert.Equal("/a/3", Core.Query.JsonPointer("/a", 3.ToString(CultureInfo.InvariantCulture)));
            Assert.Equal("/", Core.Query.JsonPointer(null, null));
        }

        /// <summary>
        /// Tests that SerializableObjectMatches walks depth-first in document order and reports correct pointers
        /// </summary>
        [Fact]
        public void SerializableObjectMatches()
        {
            Category category = new("A");

            JsonArray jsonArray = new();
            jsonArray.Add(category.ToJsonObject()!);
            jsonArray.Add(category.ToJsonObject()!);

            List<SerializableObjectMatch>? matches = Create.SerializableObjectMatches(jsonArray, null);

            Assert.NotNull(matches);
            Assert.Equal(2, matches.Count);
            Assert.Equal("/0", matches[0].Pointer);
            Assert.Equal("/1", matches[1].Pointer);
            Assert.All(matches, match => Assert.Equal(typeof(Category), match.Type));
            Assert.Equal("A", ((Category)matches[0].SerializableObject).Name);
            Assert.Equal("A", ((Category)matches[1].SerializableObject).Name);

            JsonObject wrapper = new();
            JsonArray items = new();
            JsonArray nested = new();
            nested.Add(category.ToJsonObject()!);
            items.Add(category.ToJsonObject()!);
            items.Add(nested);
            wrapper["items"] = items;

            matches = Create.SerializableObjectMatches(wrapper, null);

            Assert.NotNull(matches);
            Assert.Equal(2, matches.Count);
            Assert.Equal("/items/0", matches[0].Pointer);
            Assert.Equal("/items/1/0", matches[1].Pointer);

            matches = Create.SerializableObjectMatches(category.ToJsonObject()!, null);

            Assert.NotNull(matches);
            SerializableObjectMatch match = Assert.Single(matches);
            Assert.Equal("", match.Pointer);
            Assert.Equal(typeof(Category), match.Type);
            Assert.Equal("A", ((Category)match.SerializableObject).Name);

            JsonObject unknown = new();
            unknown["_type"] = "Unknown.Type, Unknown";
            unknown["child"] = category.ToJsonObject()!;

            matches = Create.SerializableObjectMatches(unknown, null);

            Assert.NotNull(matches);
            match = Assert.Single(matches);
            Assert.Equal("/child", match.Pointer);
            Assert.Equal(typeof(Category), match.Type);

            Category outer = new("Outer", [new Category("Inner")]);

            matches = Create.SerializableObjectMatches(outer.ToJsonObject()!, null);

            Assert.NotNull(matches);
            match = Assert.Single(matches);
            Assert.Equal("", match.Pointer);
            Assert.Equal("Outer", ((Category)match.SerializableObject).Name);

            matches = Create.SerializableObjectMatches(outer.ToJsonObject()!, type => type != typeof(Category));

            Assert.NotNull(matches);
            Assert.Empty(matches);

            Assert.Null(Create.SerializableObjectMatches(null, null));

            matches = Create.SerializableObjectMatches(new JsonArray(), null);

            Assert.NotNull(matches);
            Assert.Empty(matches);

            using CancellationTokenSource cancellationTokenSource = new();
            cancellationTokenSource.Cancel();

            Assert.Throws<OperationCanceledException>(() => Create.SerializableObjectMatches(outer.ToJsonObject()!, null, cancellationTokenSource.Token));
        }

        /// <summary>
        /// Tests that SerializableObjectMatches handles deeply nested JSON arrays without throwing
        /// </summary>
        [Fact]
        public void SerializableObjectMatches_DeepNesting()
        {
            JsonArray inner = new();
            inner.Add(new Category("Deep").ToJsonObject()!);

            for (int i = 0; i < 50000; i++)
            {
                JsonArray outer = new();
                outer.Add(inner);
                inner = outer;
            }

            List<SerializableObjectMatch>? matches = Create.SerializableObjectMatches(inner, null);

            Assert.NotNull(matches);
            SerializableObjectMatch match = Assert.Single(matches);
            Assert.Equal(typeof(Category), match.Type);
            Assert.Equal("Deep", ((Category)match.SerializableObject).Name);
        }

        /// <summary>
        /// Tests that SerializableObjectMatches pointers are culture independent
        /// </summary>
        [Fact]
        public void SerializableObjectMatches_Culture()
        {
            CultureInfo cultureInfo = CultureInfo.CurrentCulture;

            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("pl-PL");

                Category category = new("A");

                JsonArray jsonArray = new();
                jsonArray.Add(category.ToJsonObject()!);
                jsonArray.Add(category.ToJsonObject()!);

                List<SerializableObjectMatch>? matches = Create.SerializableObjectMatches(jsonArray, null);

                Assert.NotNull(matches);
                Assert.Equal(2, matches.Count);
                Assert.Equal("/0", matches[0].Pointer);
                Assert.Equal("/1", matches[1].Pointer);

                JsonObject wrapper = new();
                JsonArray items = new();
                JsonArray nested = new();
                nested.Add(category.ToJsonObject()!);
                items.Add(category.ToJsonObject()!);
                items.Add(nested);
                wrapper["items"] = items;

                matches = Create.SerializableObjectMatches(wrapper, null);

                Assert.NotNull(matches);
                Assert.Equal(2, matches.Count);
                Assert.Equal("/items/0", matches[0].Pointer);
                Assert.Equal("/items/1/0", matches[1].Pointer);
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }
    }
}
