using DiGi.Harness.Classes;
using DiGi.Harness.Interfaces;
using DiGi.Harness.WebAPI.Classes;
using Microsoft.AspNetCore.Http;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <c>call_endpoint</c>, as <see cref="Classes.GISHarnessHost"/> builds it, refuses the machines, the user's own models and the assistant's settings, reading included: the document lists each path, yet a GET on it, on a spelling of it that starts under <c>/gis/</c>, and on its address on the host is an error and sends nothing. A path under <c>/gis/</c> is still called.
        /// </summary>
        [Fact]
        public async Task GISHarnessHost_ClosedPaths()
        {
            string[] paths = ["/node/user/nodes", "/user/models", "/user/models/00000000-0000-0000-0000-000000000001/secret", "/user/assistant/settings", "/user/assistant/usage"];

            JsonObject jsonObject_Paths = new() { ["/gis/open"] = new JsonObject { ["get"] = new JsonObject() } };
            foreach (string path in paths)
            {
                jsonObject_Paths[path] = new JsonObject { ["get"] = new JsonObject() };
            }

            string swagger = new JsonObject { ["openapi"] = "3.0.4", ["paths"] = jsonObject_Paths }.ToJsonString();
            ScriptedWebApi scriptedWebApi = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(httpRequestMessage.RequestUri?.AbsolutePath == "/swagger/gis/swagger.json" ? swagger : "[]", Encoding.UTF8, "application/json"),
            });

            using Classes.GISHarnessHost gISHarnessHost = new(new ScriptedHttpClientFactory(scriptedWebApi), TimeProvider.System);
            IReadOnlyList<ITool> tools = await gISHarnessHost.ToolsAsync(new DefaultHttpContext(), new HarnessUser("anna@example.test", null, "user-token"));
            ITool tool = tools.Single(x => x.ToolDefinition.Name == Harness.Constants.ToolName.CallEndpoint);

            Assert.False((await InvokeAsync("/gis/open")).IsError);

            int count = scriptedWebApi.Requests.Count;
            foreach (string path in paths)
            {
                foreach (string path_Spelled in new[] { path, path.ToUpperInvariant(), $"/gis/..{path}", $"/gis/%2e%2e{path}", $"/{path}", $"{Constants.Default.GISWebAPIUri}{path}" })
                {
                    Assert.True((await InvokeAsync(path_Spelled)).IsError, path_Spelled);
                }
            }

            Assert.Equal(count, scriptedWebApi.Requests.Count);

            Task<ToolResultContent> InvokeAsync(string path)
            {
                return tool.InvokeAsync(new ToolUseContent("1", "call_endpoint", new JsonObject { ["method"] = "GET", ["path"] = path }.ToJsonString()));
            }
        }

        /// <summary>
        /// Tests that every POST template of the committed <c>files/Harness_GIS.json</c> is under <c>/gis/</c>, so none opens the machines or the user's settings.
        /// </summary>
        [Fact]
        public void HarnessGISFile_PostPathTemplates()
        {
            // The test output is DiGi.Test/bin/<project>, three folders below the workspace.
            string path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.GIS.WebAPI.UI", "files", Constants.Default.HarnessGISFileName);
            JsonArray jsonArray = JsonNode.Parse(File.ReadAllText(path))!["PostPathTemplates"]!.AsArray();

            Assert.NotEmpty(jsonArray);
            Assert.All(jsonArray, x => Assert.StartsWith(Constants.Default.HarnessPathPrefix, x!.GetValue<string>(), StringComparison.Ordinal));
        }
    }
}
