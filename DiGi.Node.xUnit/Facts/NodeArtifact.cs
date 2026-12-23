using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a file and an object with the same bytes have two ids, that each is the SHA-256 over the kind and the content, and that the level of compression changes nothing.
        /// </summary>
        [Fact]
        public void NodeArtifact_Id()
        {
            byte[] bytes = Encoding.UTF8.GetBytes("""[{"_type":"A.B,A","Text":"Zażółć"}]""");

            NodeArtifactContentResult nodeArtifactContentResult_Object = Query.NodeArtifactContentResult(new MemoryStream(bytes), NodeArtifactKind.Object, ["A.B"], null);
            NodeArtifactContentResult nodeArtifactContentResult_File = Query.NodeArtifactContentResult(new MemoryStream(bytes), NodeArtifactKind.File, null, null);

            Assert.Equal(System.Convert.ToHexStringLower(SHA256.HashData([.. "digi-object\n"u8, .. bytes])), nodeArtifactContentResult_Object.Sha256);
            Assert.Equal(System.Convert.ToHexStringLower(SHA256.HashData([.. "digi-file\n"u8, .. bytes])), nodeArtifactContentResult_File.Sha256);
            Assert.Equal((bytes.Length, 1), (nodeArtifactContentResult_Object.ContentBytes, nodeArtifactContentResult_Object.ElementCount));
            Assert.Equal(["A.B"], nodeArtifactContentResult_Object.TypeNames);
            Assert.Null(nodeArtifactContentResult_File.ElementCount);

            foreach (CompressionLevel compressionLevel in new[] { CompressionLevel.Fastest, CompressionLevel.SmallestSize })
            {
                MemoryStream memoryStream = new();
                using (GZipStream gZipStream = new(memoryStream, compressionLevel, leaveOpen: true))
                {
                    gZipStream.Write(bytes);
                }

                memoryStream.Position = 0;
                using GZipStream gZipStream_Read = new(memoryStream, CompressionMode.Decompress);
                Assert.Equal(nodeArtifactContentResult_Object.Sha256, Query.NodeArtifactContentResult(gZipStream_Read, NodeArtifactKind.Object, ["A.B"], null).Sha256);
            }
        }

        /// <summary>
        /// Verifies which contents of an artifact of objects are accepted: the types as text, once and at any place of their object, those of the elements from one list and those inside them from both.
        /// </summary>
        /// <param name="json">The content.</param>
        /// <param name="message">A part of the expected message, or null when the content is accepted.</param>
        [Theory]
        [InlineData("[]", null)]
        [InlineData("""[{"_type":"A.B,A"},{"_type":"A.B"}]""", null)]
        [InlineData("""[{"_type":"A.B,A","X":[{"_type":"A.C,A"},{"Free":{}},{},1,null,"_type"]}]""", null)]
        [InlineData("""[{"_type":"A.B,A","X":{"_type":"A.B,A"}}]""", null)]
        [InlineData("""[{"_type":"A.C,A"}]""", "An element has a type")]
        [InlineData("""[{"_type":"a.b,A"}]""", "An element has a type")]
        [InlineData("""[{"_type":" A.B,A"}]""", "An element has a type")]
        [InlineData("""[{"_type":7}]""", "An element has a type")]
        [InlineData("""[{"_type":null}]""", "An element has a type")]
        [InlineData("""[{"_type":["A.B"]}]""", "An element has a type")]
        [InlineData("""[{"_type":"A.B,A","X":[[{"_type":"System.Evil,A"}]]}]""", "inside an element")]
        [InlineData("""[{"_type":"A.B,A","X":{"\u005ftype":"System.Evil,A"}}]""", "inside an element")]
        [InlineData("""[{"X":1,"_type":"A.B,A"}]""", null)]
        [InlineData("""[{"X":{"Y":1,"_type":"A.C,A"},"_type":"A.B,A"}]""", null)]
        [InlineData("""[{"X":1,"_type":"A.C,A"}]""", "An element has a type")]
        [InlineData("""[{"X":{"Y":1,"_type":"System.Evil,A"},"_type":"A.B,A"}]""", "inside an element")]
        [InlineData("""[{}]""", "has no type")]
        [InlineData("""[{"X":{"_type":"A.C,A"}}]""", "has no type")]
        [InlineData("""[{"_type":"A.B,A"},{"X":1}]""", "has no type")]
        [InlineData("""[{"_type":"A.B,A","_type":"System.Evil,A"}]""", "given twice")]
        [InlineData("""[{"_type":"A.B,A","X":{"_type":"A.C,A","Y":1,"_type":"System.Evil,A"}}]""", "given twice")]
        [InlineData("""[{"X":1,"_type":"A.B,A","Y":2,"\u005ftype":"A.B,A"}]""", "given twice")]
        [InlineData("""[{"_type":"A.B,A","X":{"_type":"A.C[[A.B,A],[A.C[[A.B,A]],A]],A"}}]""", null)]
        [InlineData("""[{"_type":"A.B,A","X":{"_type":"A.C[[System.Evil,A]],A"}}]""", "inside an element")]
        [InlineData("""[{"_type":"A.B,A","X":{"_type":"A.C[[A.B,A]"}}]""", "inside an element")]
        [InlineData("""{"_type":"A.B,A"}""", "not a JSON array")]
        [InlineData("""[1]""", "not an object")]
        [InlineData("""[[]]""", "not an object")]
        [InlineData("""[{"_type":"A.B,A"}""", "not valid JSON")]
        [InlineData("""[] []""", "not valid JSON")]
        [InlineData("\uFEFF[]", "not valid JSON")]
        [InlineData("", "not valid JSON")]
        public void NodeArtifact_Types(string json, string? message)
        {
            NodeArtifactContentResult nodeArtifactContentResult = Query.NodeArtifactContentResult(new MemoryStream(Encoding.UTF8.GetBytes(json)), NodeArtifactKind.Object, ["A.B"], ["A.C"]);

            if (message is null)
            {
                Assert.Null(nodeArtifactContentResult.Message);
                Assert.NotNull(nodeArtifactContentResult.Sha256);
            }
            else
            {
                Assert.Contains(message, nodeArtifactContentResult.Message);
                Assert.Null(nodeArtifactContentResult.Sha256);
            }
        }

        /// <summary>
        /// Verifies that checking an artifact makes no object: the constructor of the type in it would throw.
        /// </summary>
        [Fact]
        public void NodeArtifact_MakesNoObject()
        {
            Type type = typeof(ConstructorCounter);
            string json = $$"""[{"_type":"{{type.FullName}},{{type.Assembly.GetName().Name}}"}]""";

            Assert.Null(Query.NodeArtifactContentResult(new MemoryStream(Encoding.UTF8.GetBytes(json)), NodeArtifactKind.Object, [type.FullName!], null).Message);
            Assert.Equal(0, ConstructorCounter.Count);

            // The control: the same type does count when somebody makes it.
            _ = Activator.CreateInstance(type);
            Assert.Equal(1, ConstructorCounter.Count);
        }

        /// <summary>
        /// Verifies the limits just inside and just outside, that a list of no types allows none, and that a compressed bomb is stopped at the limit instead of being unpacked.
        /// </summary>
        [Fact]
        public void NodeArtifact_Limits()
        {
            byte[] bytes = Encoding.UTF8.GetBytes("""[{"_type":"A.B"},{"_type":"A.B"}]""");

            Assert.Null(Query.NodeArtifactContentResult(new MemoryStream(bytes), NodeArtifactKind.Object, ["A.B"], null, bytes.Length, 2).Message);
            Assert.Contains("larger", Query.NodeArtifactContentResult(new MemoryStream(bytes), NodeArtifactKind.Object, ["A.B"], null, bytes.Length - 1, 2).Message);
            Assert.Contains("more elements", Query.NodeArtifactContentResult(new MemoryStream(bytes), NodeArtifactKind.Object, ["A.B"], null, bytes.Length, 1).Message);
            Assert.NotNull(Query.NodeArtifactContentResult(new MemoryStream(bytes), NodeArtifactKind.Object, null, ["A.B"]).Message);
            Assert.NotNull(Query.NodeArtifactContentResult(new MemoryStream(bytes), NodeArtifactKind.Undefined, ["A.B"], null).Message);
            Assert.NotNull(Query.NodeArtifactContentResult(null, NodeArtifactKind.File, null, null).Message);
            Assert.Contains("unpacked", Query.NodeArtifactContentResult(new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress), NodeArtifactKind.File, null, null).Message);

            MemoryStream memoryStream = new();
            using (GZipStream gZipStream = new(memoryStream, CompressionLevel.Fastest, leaveOpen: true))
            {
                gZipStream.Write(new byte[20_000_000]);
            }

            memoryStream.Position = 0;
            NodeArtifactContentResult nodeArtifactContentResult = Query.NodeArtifactContentResult(new GZipStream(memoryStream, CompressionMode.Decompress), NodeArtifactKind.File, null, null, 1_000_000);
            Assert.Contains("larger", nodeArtifactContentResult.Message);
            Assert.InRange(nodeArtifactContentResult.ContentBytes, 1_000_001, 1_100_000);
        }

        /// <summary>
        /// Verifies that the answer does not depend on where the reads of the stream end, also when a value is longer than the buffer.
        /// </summary>
        /// <param name="size">The most bytes one read gives.</param>
        [Theory]
        [InlineData(1)]
        [InlineData(7)]
        [InlineData(65536)]
        public void NodeArtifact_SplitReads(int size)
        {
            // One byte for each read of a long value would only test the patience of the machine.
            string text = new('ż', size == 1 ? 100 : 100_000);
            string json = "[" + string.Join(",", Enumerable.Range(0, 50).Select(x => $$$"""{"_type":"A.B,A","X":{"_type":"A.C,A","T":"{{{(x == 25 ? text : "a")}}}"}}""")) + "]";
            byte[] bytes = Encoding.UTF8.GetBytes(json);

            NodeArtifactContentResult nodeArtifactContentResult = Query.NodeArtifactContentResult(new SplitStream(bytes, size), NodeArtifactKind.Object, ["A.B"], ["A.C"]);

            Assert.Null(nodeArtifactContentResult.Message);
            Assert.Equal((50, bytes.Length), (nodeArtifactContentResult.ElementCount, nodeArtifactContentResult.ContentBytes));
            Assert.Equal(System.Convert.ToHexStringLower(SHA256.HashData([.. "digi-object\n"u8, .. bytes])), nodeArtifactContentResult.Sha256);
        }

        /// <summary>
        /// Verifies which file names an artifact may have.
        /// </summary>
        /// <param name="fileName">The file name.</param>
        /// <param name="expected">The expected answer.</param>
        [Theory]
        [InlineData("Zażółć 1.epw", true)]
        [InlineData(".hidden", true)]
        [InlineData("console.csv", true)]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData(" ", false)]
        [InlineData("..", false)]
        [InlineData("a.", false)]
        [InlineData("a ", false)]
        [InlineData("../a.csv", false)]
        [InlineData("a\\b.csv", false)]
        [InlineData("c:a.csv", false)]
        [InlineData("a\n.csv", false)]
        [InlineData("NUL .txt", false)]
        [InlineData("com1.csv", false)]
        [InlineData("lpt\u00B9", false)]
        public void IsArtifactFileName_Rules(string? fileName, bool expected)
        {
            Assert.Equal(expected, Query.IsArtifactFileName(fileName));
        }

        /// <summary>
        /// Verifies that the longest file name has 255 characters.
        /// </summary>
        [Fact]
        public void IsArtifactFileName_Length()
        {
            Assert.True(Query.IsArtifactFileName(new string('a', 255)));
            Assert.False(Query.IsArtifactFileName(new string('a', 256)));
        }

        private sealed class ConstructorCounter
        {
            public ConstructorCounter()
            {
                Count++;
            }

            public static int Count { get; private set; }
        }

        private sealed class SplitStream(byte[] bytes, int size) : MemoryStream(bytes)
        {
            public override int Read(byte[] buffer, int offset, int count)
            {
                return base.Read(buffer, offset, Math.Min(count, size));
            }
        }
    }
}
