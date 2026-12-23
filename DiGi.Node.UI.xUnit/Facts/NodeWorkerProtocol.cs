using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Runtime.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that every line the worker writes is read with its values, also under a culture that writes numbers differently.
        /// </summary>
        [Fact]
        public void NodeWorker_MessageValid()
        {
            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                foreach (string name in new string[] { "en-US", "pl-PL" })
                {
                    CultureInfo.CurrentCulture = new CultureInfo(name);

                    Assert.Equal(NodeSandboxMode.Lpac, Create.NodeWorkerMessage("{\"type\":\"started\",\"sandbox\":2}")!.NodeSandboxMode);

                    NodeWorkerMessage progress = Create.NodeWorkerMessage("{\"type\":\"progress\",\"current\":1000,\"total\":2000,\"message\":\"Łódź\"}")!;
                    Assert.Equal((NodeWorkerMessageType.Progress, 1000L, 2000L, "Łódź"), (progress.NodeWorkerMessageType, progress.Current, progress.Total, progress.Message));
                    Assert.Null(Create.NodeWorkerMessage("{\"type\":\"progress\",\"current\":0,\"total\":null}")!.Total);

                    NodeWorkerMessage log = Create.NodeWorkerMessage("{\"type\":\"log\",\"level\":3,\"message\":\"slow\"}")!;
                    Assert.Equal((NodeWorkerMessageType.Log, NodeLogLevel.Warning, "slow"), (log.NodeWorkerMessageType, log.NodeLogLevel, log.Message));

                    NodeWorkerMessage checkpoint = Create.NodeWorkerMessage("{\"type\":\"checkpoint\",\"id\":7,\"json\":\"{\\\"i\\\":1}\"}")!;
                    Assert.Equal((NodeWorkerMessageType.Checkpoint, 7L, "{\"i\":1}"), (checkpoint.NodeWorkerMessageType, checkpoint.Id, checkpoint.Json));

                    Assert.Equal("{\"ok\":true}", Create.NodeWorkerMessage("{\"type\":\"result\",\"json\":\"{\\\"ok\\\":true}\"}")!.Json);
                    Assert.Null(Create.NodeWorkerMessage("{\"type\":\"result\"}")!.Json);

                    NodeWorkerMessage error = Create.NodeWorkerMessage("{\"type\":\"error\",\"errorType\":\"E\",\"message\":\"M\",\"outOfMemory\":true}")!;
                    Assert.Equal((NodeWorkerMessageType.Error, "E", "M", true), (error.NodeWorkerMessageType, error.ErrorType, error.Message, error.IsOutOfMemory));
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }

        /// <summary>
        /// Verifies that a line the worker never writes is refused and throws nothing.
        /// </summary>
        /// <param name="line">The line.</param>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Hello")]
        [InlineData("[]")]
        [InlineData("null")]
        [InlineData("{}")]
        [InlineData("{\"type\":1}")]
        [InlineData("{\"type\":\"start\"}")]
        [InlineData("{\"type\":\"Result\"}")]
        [InlineData("\uFEFF{\"type\":\"result\"}")]
        [InlineData("{\"type\":\"result\"")]
        [InlineData("{\"type\":\"result\",\"json\":\"{\"}")]
        [InlineData("{\"type\":\"result\",\"json\":\"\"}")]
        [InlineData("{\"type\":\"result\",\"json\":{}}")]
        [InlineData("{\"type\":\"started\"}")]
        [InlineData("{\"type\":\"started\",\"sandbox\":0}")]
        [InlineData("{\"type\":\"started\",\"sandbox\":4294967298}")]
        [InlineData("{\"type\":\"progress\"}")]
        [InlineData("{\"type\":\"progress\",\"current\":-1}")]
        [InlineData("{\"type\":\"progress\",\"current\":1.5}")]
        [InlineData("{\"type\":\"progress\",\"current\":\"1\"}")]
        [InlineData("{\"type\":\"progress\",\"current\":1,\"total\":-1}")]
        [InlineData("{\"type\":\"progress\",\"current\":99999999999999999999}")]
        [InlineData("{\"type\":\"log\",\"level\":2}")]
        [InlineData("{\"type\":\"log\",\"level\":0,\"message\":\"m\"}")]
        [InlineData("{\"type\":\"log\",\"level\":5,\"message\":\"m\"}")]
        [InlineData("{\"type\":\"checkpoint\",\"json\":\"{}\"}")]
        [InlineData("{\"type\":\"checkpoint\",\"id\":1}")]
        [InlineData("{\"type\":\"output\",\"id\":0}")]
        [InlineData("{\"type\":\"output\",\"name\":\"a/b\",\"id\":0}")]
        [InlineData("{\"type\":\"output\",\"name\":\"a\"}")]
        [InlineData("{\"type\":\"output\",\"name\":\"a\",\"id\":-1}")]
        [InlineData("{\"type\":\"output\",\"name\":\"a\",\"id\":1000}")]
        [InlineData("{\"type\":\"output\",\"name\":\"a\",\"id\":0,\"fileName\":\"a.csv\"}")]
        [InlineData("{\"type\":\"output\",\"name\":\"a\",\"id\":0,\"fileName\":\"a.csv\",\"mediaType\":\"csv\"}")]
        public void NodeWorker_MessageBroken(string? line)
        {
            Assert.Null(Create.NodeWorkerMessage(line));
        }

        /// <summary>
        /// Verifies the size limits of a checkpoint and a result just at and just above them, and that a long text is cut and not refused.
        /// </summary>
        [Fact]
        public void NodeWorker_MessageSizes()
        {
            Assert.NotNull(Create.NodeWorkerMessage(line("checkpoint", 256 * 1024)));
            Assert.Null(Create.NodeWorkerMessage(line("checkpoint", (256 * 1024) + 1)));
            Assert.NotNull(Create.NodeWorkerMessage(line("result", 1024 * 1024)));
            Assert.Null(Create.NodeWorkerMessage(line("result", (1024 * 1024) + 1)));

            Assert.Equal(500, Create.NodeWorkerMessage(new JsonObject() { ["type"] = "log", ["level"] = 2, ["message"] = new string('a', 5000) }.ToJsonString())!.Message!.Length);

            static string line(string type, int bytes) => new JsonObject() { ["type"] = type, ["id"] = 1, ["json"] = string.Concat("\"", new string('a', bytes - 2), "\"") }.ToJsonString();
        }

        /// <summary>
        /// Verifies that lines arrive whole whatever the pieces they come in, and that a last line without an end is dropped.
        /// </summary>
        [Fact]
        public async Task NodeWorker_LineReader()
        {
            byte[] bytes = Encoding.UTF8.GetBytes("Łódź\n\n{\"a\":1}\nrest");
            foreach (int size in new int[] { 1, 2, 3, 1000 })
            {
                NodeWorkerLineReader nodeWorkerLineReader = new(new PieceStream(bytes, size));

                Assert.Equal("Łódź", await nodeWorkerLineReader.ReadAsync());
                Assert.Equal(string.Empty, await nodeWorkerLineReader.ReadAsync());
                Assert.Equal("{\"a\":1}", await nodeWorkerLineReader.ReadAsync());
                Assert.Null(await nodeWorkerLineReader.ReadAsync());
                Assert.False(nodeWorkerLineReader.IsBroken);
            }
        }

        /// <summary>
        /// Verifies that a line just at the limit passes, that one byte more or bytes that are no UTF-8 end the reading, and that an endless line does not fill the memory.
        /// </summary>
        [Fact]
        public async Task NodeWorker_LineReaderBroken()
        {
            NodeWorkerLineReader nodeWorkerLineReader = new(new MemoryStream(Encoding.UTF8.GetBytes("12345\n123456\n1\n")), 5);
            Assert.Equal("12345", await nodeWorkerLineReader.ReadAsync());
            Assert.Null(await nodeWorkerLineReader.ReadAsync());
            Assert.True(nodeWorkerLineReader.IsBroken);
            Assert.Null(await nodeWorkerLineReader.ReadAsync());

            nodeWorkerLineReader = new NodeWorkerLineReader(new MemoryStream([0xFF, 0xFE, (byte)'\n']));
            Assert.Null(await nodeWorkerLineReader.ReadAsync());
            Assert.True(nodeWorkerLineReader.IsBroken);

            PieceStream pieceStream = new([.. Enumerable.Repeat((byte)'a', 1_000_000)], 1000);
            nodeWorkerLineReader = new NodeWorkerLineReader(pieceStream, 5000);
            Assert.Null(await nodeWorkerLineReader.ReadAsync());
            Assert.True(nodeWorkerLineReader.IsBroken);
            Assert.True(pieceStream.Position < 10_000);
        }

        /// <summary>
        /// Verifies that the start line is one line with every value, and that nothing starts when the place of a file is unknown.
        /// </summary>
        [Fact]
        public void NodeWorker_StartLine()
        {
            PackageManifest packageManifest = WorkerManifest(PackageKind.Task, null, null);
            Dictionary<string, string> paths = new() { ["lib/a.dll"] = @"C:\cache\00" };

            string line = Create.NodeWorkerStartLine(packageManifest, paths, "{\n\"city\":\"Łódź\"}", "{\"i\":1}", @"C:\jobs\1")!;
            Assert.DoesNotContain('\n', line);
            Assert.Contains("Łódź", line, StringComparison.Ordinal);

            JsonNode jsonNode = JsonNode.Parse(line)!;
            Assert.Equal("start", (string?)jsonNode["type"]);
            Assert.Equal("a.dll", (string?)jsonNode["assembly"]);
            Assert.Equal("A.Task", (string?)jsonNode["entryType"]);
            Assert.Equal(@"C:\cache\00", (string?)jsonNode["files"]!["lib/a.dll"]);
            Assert.Equal("{\n\"city\":\"Łódź\"}", (string?)jsonNode["json"]);
            Assert.Equal("{\"i\":1}", (string?)jsonNode["checkpointJson"]);
            Assert.Equal(@"C:\jobs\1", (string?)jsonNode["scratchDirectory"]);

            Assert.Null(Create.NodeWorkerStartLine(packageManifest, new Dictionary<string, string>(), null, null, @"C:\jobs\1"));
            Assert.Null(Create.NodeWorkerStartLine(packageManifest, null, null, null, @"C:\jobs\1"));
            Assert.Null(Create.NodeWorkerStartLine(packageManifest, paths, null, null, null));
            Assert.Null(Create.NodeWorkerStartLine(null, paths, null, null, @"C:\jobs\1"));
        }

        // Gives its bytes in pieces of a fixed size, as a pipe may.
        private sealed class PieceStream(byte[] bytes, int size) : MemoryStream(bytes)
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, System.Threading.CancellationToken cancellationToken = default)
            {
                return ValueTask.FromResult(Read(buffer.Span[..Math.Min(size, buffer.Length)]));
            }
        }
    }
}
