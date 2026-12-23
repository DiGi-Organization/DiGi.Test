using DiGi.Node.Runtime.Classes;
using DiGi.Node.Runtime.Interfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    /// <summary>
    /// The step the sandbox facts run as a package. The parameters name what to do.
    /// </summary>
    public class NodeSandboxStep : INodeStep
    {
        /// <inheritdoc/>
        public async Task<NodeStepResult> ExecuteAsync(INodeStepContext nodeStepContext)
        {
            switch ((string?)JsonNode.Parse(nodeStepContext.ParametersJson!)!["do"])
            {
                case "sum":
                    IReadOnlyList<NodeSandboxObject> nodeSandboxObjects = await nodeStepContext.Inputs["models"].Artifacts[0].ObjectsAsync<NodeSandboxObject>() ?? throw new InvalidOperationException("The input holds something else.");
                    string text = File.ReadAllText((await nodeStepContext.Inputs["weather"].SingleFileAsync())!);
                    double sum = nodeSandboxObjects.Sum(x => x.Number);

                    foreach (NodeSandboxObject nodeSandboxObject in nodeSandboxObjects)
                    {
                        await nodeStepContext.AddOutputAsync("doubled", new NodeSandboxObject(2 * nodeSandboxObject.Number));
                    }

                    File.WriteAllText(Path.Combine(nodeStepContext.ScratchDirectory!, "report.csv"), text);
                    await nodeStepContext.AddOutputFileAsync("con", "report.csv");
                    return NodeStepResult.Succeeded(new JsonObject() { ["sum"] = sum, ["scratch"] = nodeStepContext.ScratchDirectory, ["written"] = File.ReadAllText(Path.Combine(nodeStepContext.ScratchDirectory!, "..", "outputs", "1", "0")) }.ToJsonString());

                case "quiet":
                    File.WriteAllText(Path.Combine(nodeStepContext.ScratchDirectory!, "report.csv"), "a");
                    await nodeStepContext.AddOutputFileAsync("con", "report.csv");
                    return NodeStepResult.Succeeded();

                case "nothing":
                    return NodeStepResult.Succeeded();

                case "fail":
                    return NodeStepResult.Failed("No roof: Łódź");

                case "null":
                    return null!;

                case "forge":
                    // Tells a file the manifest does not declare, past the worker.
                    object nodeJobContext = nodeStepContext.GetType().GetField("nodeJobContext", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(nodeStepContext)!;
                    object channel = nodeJobContext.GetType().GetField("nodeWorkerChannel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(nodeJobContext)!;
                    channel.GetType().GetMethod("Write")!.Invoke(channel, ["output", new Action<System.Text.Json.Utf8JsonWriter>(x => { x.WriteString("name", "other"); x.WriteNumber("id", 0); })]);
                    await Task.Delay(System.Threading.Timeout.Infinite);
                    return NodeStepResult.Succeeded();

                default:
                    throw new ArgumentException("Unknown action");
            }
        }
    }
}
