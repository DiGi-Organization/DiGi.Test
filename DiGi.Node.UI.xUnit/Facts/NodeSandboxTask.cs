using DiGi.Node.Runtime.Enums;
using DiGi.Node.Runtime.Interfaces;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    /// <summary>
    /// The task the sandbox facts run as a package: the worker loads this assembly and nothing of it that needs xUnit. The input names what to do.
    /// </summary>
    public class NodeSandboxTask : INodeTask
    {
        // Keeps what the greedy job took.
        private static readonly List<byte[]> blocks = [];

        /// <inheritdoc/>
        public async Task<string?> ExecuteAsync(INodeJobContext nodeJobContext)
        {
            JsonNode jsonNode = JsonNode.Parse(nodeJobContext.InputJson!)!;
            switch ((string?)jsonNode["do"])
            {
                case "sum":
                    Console.WriteLine("{\"type\":\"result\",\"json\":\"{}\"}");
                    using (Stream stream = Console.OpenStandardOutput())
                    {
                        stream.Write("not a line of the protocol\n"u8);
                    }

                    nodeJobContext.Log(NodeLogLevel.Warning, "Adding {Count} numbers in {City}", 2, "Łódź");
                    nodeJobContext.Log(NodeLogLevel.Undefined, null);
                    nodeJobContext.Report(-1, -1, new string('a', 499) + "\U0001F600");
                    return new JsonObject() { ["ok"] = true, ["sum"] = jsonNode["values"]!.AsArray().Sum(x => (int)x!), ["culture"] = CultureInfo.CurrentCulture.Name, ["half"] = 0.5.ToString(CultureInfo.CurrentCulture) }.ToJsonString();

                case "processors":
                    ManualResetEventSlim manualResetEventSlim = new(false);
                    Thread[] threads = [.. Enumerable.Range(0, 8).Select(_ => new Thread(() => { while (!manualResetEventSlim.IsSet) { } }))];
                    Array.ForEach(threads, x => x.Start());
                    TimeSpan timeSpan = Process.GetCurrentProcess().TotalProcessorTime;
                    Stopwatch stopwatch = Stopwatch.StartNew();
                    Thread.Sleep(1500);
                    double used = (Process.GetCurrentProcess().TotalProcessorTime - timeSpan).TotalSeconds / stopwatch.Elapsed.TotalSeconds;
                    manualResetEventSlim.Set();
                    return new JsonObject() { ["count"] = Environment.ProcessorCount, ["used"] = used, ["priority"] = Process.GetCurrentProcess().PriorityClass.ToString() }.ToJsonString();

                case "measured":
                    // Two threads until they have used 20 s of processor time together: 10 s each, or longer on a busy computer.
                    for (int i = 0; i < 128; i++)
                    {
                        blocks.Add(new byte[8 * 1024 * 1024]);
                        Array.Fill(blocks[^1], (byte)1);
                    }

                    ManualResetEventSlim manualResetEventSlim_Measured = new(false);
                    Stopwatch stopwatch_Measured = Stopwatch.StartNew();
                    TimeSpan timeSpan_Measured = Process.GetCurrentProcess().TotalProcessorTime;
                    Array.ForEach([1, 2], _ => new Thread(() => { while (!manualResetEventSlim_Measured.IsSet) { } }).Start());
                    while (Process.GetCurrentProcess().TotalProcessorTime - timeSpan_Measured < TimeSpan.FromSeconds(20))
                    {
                        Thread.Sleep(20);
                    }

                    manualResetEventSlim_Measured.Set();
                    return new JsonObject() { ["seconds"] = stopwatch_Measured.Elapsed.TotalSeconds }.ToJsonString();

                case "greedy":
                    while (true)
                    {
                        byte[] bytes = new byte[8 * 1024 * 1024];
                        Array.Fill(bytes, (byte)1);
                        blocks.Add(bytes);
                    }

                case "files":
                    File.WriteAllText(Path.Combine(nodeJobContext.ScratchDirectory!, "a.txt"), "Łódź");
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "b.txt"), "b");
                    return new JsonObject()
                    {
                        ["scratch"] = nodeJobContext.ScratchDirectory,
                        ["temp"] = Path.GetTempPath(),
                        ["above"] = attempt(() => File.WriteAllText(Path.Combine(nodeJobContext.ScratchDirectory!, "..", "c.txt"), "c")),
                        ["secret"] = attempt(() => File.ReadAllText((string)jsonNode["secret"]!)),
                        ["cache"] = attempt(() => File.WriteAllText((string)jsonNode["cache"]! + ".new", "x")),
                        ["child"] = attempt(() => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit") { UseShellExecute = false })!.Dispose()),
                        ["user"] = Environment.GetEnvironmentVariable("USERPROFILE"),
                    }.ToJsonString();

                case "inputs":
                    return new JsonObject()
                    {
                        ["own"] = attempt(() => File.ReadAllText((string)jsonNode["own"]!)),
                        ["other"] = attempt(() => File.ReadAllText((string)jsonNode["other"]!)),
                        ["write"] = attempt(() => File.AppendAllText((string)jsonNode["own"]!, "x")),
                        ["new"] = attempt(() => File.WriteAllText((string)jsonNode["own"]! + ".new", "x")),
                        ["delete"] = attempt(() => File.Delete((string)jsonNode["own"]!)),
                    }.ToJsonString();

                case "stop":
                    // Stops when asked, with a last checkpoint and the cancelled token, as packages do.
                    nodeJobContext.Report(1, 2, "waiting");
                    try
                    {
                        await Task.Delay(Timeout.Infinite, nodeJobContext.CancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        await nodeJobContext.SaveCheckpointAsync("{\"last\":true}", CancellationToken.None);
                        throw;
                    }

                    return null;

                case "checkpoint":
                    bool isSaved = await nodeJobContext.SaveCheckpointAsync("{\"step\":1}", nodeJobContext.CancellationToken);
                    bool isBrokenSaved = await nodeJobContext.SaveCheckpointAsync("{", nodeJobContext.CancellationToken);
                    bool isLargeSaved = await nodeJobContext.SaveCheckpointAsync("\"" + new string('a', 256 * 1024) + "\"", nodeJobContext.CancellationToken);
                    return new JsonObject() { ["from"] = nodeJobContext.CheckpointJson, ["saved"] = isSaved, ["broken"] = isBrokenSaved, ["large"] = isLargeSaved }.ToJsonString();

                case "stubborn":
                    nodeJobContext.Report(1, 2, "running");
                    Thread.Sleep(Timeout.Infinite);
                    return null;

                case "flood":
                    for (int i = 0; i < 20000; i++)
                    {
                        nodeJobContext.Log(NodeLogLevel.Information, "{Number}", i);
                    }

                    return "{}";

                case "runtime":
                    return new JsonObject() { ["directory"] = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory() }.ToJsonString();

                case "early":
                    nodeJobContext.Log(NodeLogLevel.Information, "Before anybody listens");
                    await Task.Delay(1500);
                    return "{}";

                case "throw":
                    throw new ArgumentException("Wrong input: Łódź");

                case "thread":
                    new Thread(() => throw new InvalidOperationException("On another thread")).Start();
                    Thread.Sleep(Timeout.Infinite);
                    return null;

                case "exit":
                    Environment.Exit(0);
                    return null;

                case "text":
                    return "not JSON";

                case "large":
                    return "\"" + new string('a', 1024 * 1024) + "\"";

                case "load":
                    Assembly assembly = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(NodeSandboxTask).Assembly)!.LoadFromAssemblyName(new AssemblyName("Facts.Dependency"));
                    return new JsonObject() { ["version"] = assembly.GetName().Version!.ToString() }.ToJsonString();

                case "native":
                    nint handle = System.Runtime.InteropServices.NativeLibrary.Load("facts_native", typeof(NodeSandboxTask).Assembly, null);
                    return new JsonObject() { ["found"] = System.Runtime.InteropServices.NativeLibrary.TryGetExport(handle, "GetFileVersionInfoSizeW", out _) }.ToJsonString();

                case "attack":
                    // Reaches into the worker and writes a line of its own.
                    object channel = nodeJobContext.GetType().GetField("nodeWorkerChannel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(nodeJobContext)!;
                    channel.GetType().GetMethod("Write")!.Invoke(channel, ["attack", null]);
                    Thread.Sleep(Timeout.Infinite);
                    return null;

                default:
                    return null;
            }

            static string attempt(Action action)
            {
                try
                {
                    action();
                    return "allowed";
                }
                catch (Exception exception)
                {
                    return exception.GetType().Name;
                }
            }
        }
    }
}
