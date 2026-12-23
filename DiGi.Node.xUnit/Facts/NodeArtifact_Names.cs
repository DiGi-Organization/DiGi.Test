using DiGi.Core.Classes;
using DiGi.Node.Enums;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies how a type name is split into the type and its arguments, and that anything else is refused.
        /// </summary>
        /// <param name="typeName">The type name.</param>
        /// <param name="expected">The names, separated by a vertical bar, or null when the text is no type name.</param>
        [Theory]
        [InlineData("A.B", "A.B")]
        [InlineData("A.B+C,Assembly", "A.B+C")]
        [InlineData("A.B, Assembly, Version=1.0.0.0, Culture=neutral", "A.B")]
        [InlineData("A.B`1[[A.C,X]],Y", "A.B`1|A.C")]
        [InlineData("A.B`1[[A.C]]", "A.B`1|A.C")]
        [InlineData("A.B`2[[A.C`1[[A.D,X]],X],[A.E,X]],Y", "A.B`2|A.C`1|A.D|A.E")]
        [InlineData(null, null)]
        [InlineData(" ", null)]
        [InlineData(" A.B", null)]
        [InlineData(",A", null)]
        [InlineData("A.B[]", null)]
        [InlineData("A.B[A.C]", null)]
        [InlineData("A.B[[A.C,X]", null)]
        [InlineData("A.B[[A.C,X", null)]
        [InlineData("A.B]]", null)]
        [InlineData("A.B[[A.C,X]],Y]]", null)]
        [InlineData("A.B[[]],Y", null)]
        [InlineData("A.B[[A.C,X],A.D],Y", null)]
        [InlineData("A.B[[A.C,X]]Z", null)]
        [InlineData("A.B[[A.C,X],", null)]
        public void TypeNames(string? typeName, string? expected)
        {
            Assert.Equal(expected?.Split('|'), Query.TypeNames(typeName));
        }

        /// <summary>
        /// Verifies that a name with very many arguments inside each other is read without recursion, which would end the process.
        /// </summary>
        [Fact]
        public void TypeNames_Deep()
        {
            const int count = 200000;
            string typeName = string.Concat(Enumerable.Repeat("A[[", count)) + "A" + string.Concat(Enumerable.Repeat("]]", count));

            Assert.Equal(count + 1, Query.TypeNames(typeName)?.Count);
            Assert.Null(Query.TypeNames(typeName + "]]"));
        }

        /// <summary>
        /// Verifies that the type list of an assembly holds its serializable types, a generic one as its definition, and no others, and that the names a real object is written with are covered by it.
        /// </summary>
        [Fact]
        public void SerializableTypeNames()
        {
            List<string> typeNames = Query.SerializableTypeNames([typeof(SerializableObject).Assembly])!;

            Assert.Contains(typeof(Core.Interfaces.ISerializableObject).FullName!, typeNames);
            Assert.Contains(typeof(GuidReference).FullName!, typeNames);
            Assert.Contains(typeof(Range<>).FullName!, typeNames);
            Assert.DoesNotContain(typeof(Core.Query).FullName!, typeNames);
            Assert.Equal(typeNames.Distinct().Order(System.StringComparer.Ordinal), typeNames);
            Assert.All(typeNames, x => Assert.Equal([x], Query.TypeNames(x)));

            Assert.Superset(Query.TypeNames(Core.Query.FullTypeName(typeof(Range<double>)))!.ToHashSet(), typeNames.ToHashSet());
            Assert.Null(Query.SerializableTypeNames(null));
        }

        /// <summary>
        /// Verifies when the server takes files (18 §4.6): the larger floor counts, half of it stops the outputs of jobs, and a disk that cannot be measured stops everything.
        /// </summary>
        /// <param name="usedGB">All stored artifacts in GB.</param>
        /// <param name="freeGB">The free space in GB.</param>
        /// <param name="diskGB">The size of the disk in GB.</param>
        /// <param name="nodeStorageState">The expected state.</param>
        [Theory]
        [InlineData(0, 400, 400, NodeStorageState.Available)]
        [InlineData(100, 400, 400, NodeStorageState.Available)]
        [InlineData(101, 400, 400, NodeStorageState.Limited)]
        [InlineData(0, 50, 400, NodeStorageState.Available)]
        [InlineData(0, 49, 400, NodeStorageState.Limited)]
        [InlineData(0, 25, 400, NodeStorageState.Limited)]
        [InlineData(0, 24, 400, NodeStorageState.Full)]
        [InlineData(101, 24, 400, NodeStorageState.Full)]
        [InlineData(0, 199, 2000, NodeStorageState.Limited)]
        [InlineData(0, 99, 2000, NodeStorageState.Full)]
        [InlineData(0, 0, 0, NodeStorageState.Undefined)]
        [InlineData(0, -1, 400, NodeStorageState.Undefined)]
        public void NodeStorageStates(long usedGB, long freeGB, long diskGB, NodeStorageState nodeStorageState)
        {
            const long gigabyte = Constants.Limit.GigabyteBytes;

            Assert.Equal(nodeStorageState, Query.NodeStorageState(usedGB * gigabyte, freeGB * gigabyte, diskGB * gigabyte, 100, 50, 10));
        }

        /// <summary>
        /// Verifies which texts are an id of an artifact and which are a media type; both reach a place where another text would do harm.
        /// </summary>
        [Fact]
        public void ArtifactTexts()
        {
            Assert.True(Query.IsSha256(new string('a', 64)));
            Assert.All(new[] { null, "", new string('A', 64), new string('a', 63), new string('a', 65), "../" + new string('a', 61), new string('g', 64) }, x => Assert.False(Query.IsSha256(x)));

            Assert.All(new[] { "text/csv", "application/vnd.a.b+json" }, x => Assert.True(Query.IsMediaType(x)));
            Assert.All(new[] { null, "", "text", "text/", "/csv", "text/csv/x", "text/csv; charset=utf-8", "text/c sv", "text/csv\r\nX: 1", "text/" + new string('a', 200) }, x => Assert.False(Query.IsMediaType(x)));
        }
    }
}
