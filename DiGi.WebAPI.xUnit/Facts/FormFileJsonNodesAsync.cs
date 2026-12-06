using DiGi.WebAPI.Classes;
using Microsoft.AspNetCore.Http;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that every uploaded file gets its own entry: two valid JSON files parse, the invalid one between them carries an error naming the file and the line, and it does not stop the file after it.
        /// <para>Also pins the two edges of the contract: a null collection gives null, and a cancelled token is rethrown rather than reported as an unreadable file.</para>
        /// </summary>
        [Fact]
        public async Task FormFileJsonNodesAsync()
        {
            List<IFormFile> formFiles =
            [
                CreateFormFile("scene.json", "{ \"Name\": \"Scene\", \"Count\": 2 }"),
                CreateFormFile("broken.json", "{\n  \"Name\": \"Broken\",\n  \"Count\": 2,,\n}"),
                CreateFormFile("list.json", "[1, 2, 3]"),
            ];

            List<FormFileJsonNode>? formFileJsonNodes = await formFiles.FormFileJsonNodesAsync();

            Assert.NotNull(formFileJsonNodes);
            Assert.Equal(3, formFileJsonNodes.Count);

            Assert.Equal("scene.json", formFileJsonNodes[0].FileName);
            Assert.Null(formFileJsonNodes[0].Error);
            Assert.Equal("Scene", formFileJsonNodes[0].JsonNode?["Name"]?.GetValue<string>());

            Assert.Equal("broken.json", formFileJsonNodes[1].FileName);
            Assert.Null(formFileJsonNodes[1].JsonNode);
            Assert.NotNull(formFileJsonNodes[1].Error);
            Assert.StartsWith("broken.json: not valid JSON (line 3,", formFileJsonNodes[1].Error);

            Assert.Equal("list.json", formFileJsonNodes[2].FileName);
            Assert.Null(formFileJsonNodes[2].Error);
            Assert.Equal(3, (formFileJsonNodes[2].JsonNode as JsonArray)?.Count);

            Assert.Null(await ((IEnumerable<IFormFile>?)null).FormFileJsonNodesAsync());

            using CancellationTokenSource cancellationTokenSource = new();
            await cancellationTokenSource.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => formFiles.FormFileJsonNodesAsync(cancellationTokenSource.Token));

            static FormFile CreateFormFile(string fileName, string json)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", fileName);
            }
        }
    }
}
