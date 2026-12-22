using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // Set only in the process the fact below starts and kills.
        private const string WriteLoopDirectoryVariable = "DIGI_NODE_UI_XUNIT_WRITE_LOOP";

        private const string WriteLoopParentVariable = "DIGI_NODE_UI_XUNIT_WRITE_LOOP_PARENT";

        private const string WriteLoopSizeVariable = "DIGI_NODE_UI_XUNIT_WRITE_LOOP_SIZE";

        private const int WriteLoopEntries = 40;

        // Each writes its own files, so one kill cuts as many writes.
        private const int WriteLoopWriters = 8;

        private static readonly Guid WriteLoopOutboxJobId = new("33333333-3333-3333-3333-333333333333");

        /// <summary>
        /// The process that <see cref="NodeAtomicWrite_KilledWriterLeavesWholeFiles"/> kills: eight threads, each writing its journal.json and one outbox file over and over. It does nothing in an ordinary run, and ends by itself after 20 seconds or when its parent is gone.
        /// </summary>
        [Fact]
        public void NodeAtomicWrite_WriteLoopChild()
        {
            string? directoryPath = Environment.GetEnvironmentVariable(WriteLoopDirectoryVariable);
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return;
            }

            using Process process_Parent = Process.GetProcessById(int.Parse(Environment.GetEnvironmentVariable(WriteLoopParentVariable)!, CultureInfo.InvariantCulture));

            int size = int.Parse(Environment.GetEnvironmentVariable(WriteLoopSizeVariable)!, CultureInfo.InvariantCulture);
            Stopwatch stopwatch = Stopwatch.StartNew();
            using CountdownEvent countdownEvent = new(WriteLoopWriters);
            List<Thread> threads = [.. Enumerable.Range(0, WriteLoopWriters).Select(x => new Thread(() => WriteLoop(Path.Combine(directoryPath, x.ToString(CultureInfo.InvariantCulture)), size, countdownEvent, () => stopwatch.Elapsed < TimeSpan.FromSeconds(20) && !process_Parent.HasExited)) { IsBackground = true })];
            threads.ForEach(x => x.Start());

            if (countdownEvent.Wait(TimeSpan.FromSeconds(20)))
            {
                File.WriteAllText(Path.Combine(directoryPath, "writing"), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            }

            threads.ForEach(x => x.Join());
        }

        // One writer; it signals once its journal holds every entry.
        private static void WriteLoop(string directoryPath, int size, CountdownEvent countdownEvent, Func<bool> func)
        {
            NodeJobStore nodeJobStore = new(directoryPath);
            NodeOutboxStore nodeOutboxStore = new(directoryPath);
            string padding = new('a', size);

            for (int version = 0; func(); version++)
            {
                Guid jobId = WriteLoopJobId(version % WriteLoopEntries);
                nodeJobStore.Write(new NodeJournalEntry(jobId, Guid.NewGuid(), padding, nodeJobStore.JobDirectory(jobId), DateTimeOffset.UtcNow, version, 86400));
                nodeOutboxStore.Write(new NodeOutboxEntry(WriteLoopOutboxJobId, Guid.NewGuid(), NodeOutboxKind.Complete, NodeJobReason.Undefined, "{\"version\":" + version.ToString(CultureInfo.InvariantCulture) + ",\"padding\":\"" + new string('b', WriteLoopEntries * size) + "\"}", null, null, null, DateTimeOffset.UtcNow));

                if (version == WriteLoopEntries)
                {
                    countdownEvent.Signal();
                }
            }
        }

        /// <summary>
        /// A process killed while it writes journal.json and the outbox leaves each file whole: the old one or the new one, never a broken or a missing one.
        /// <para>Large files cut a write of the temporary file; small ones cut more often the step that puts it in the place of the old one.</para>
        /// <para>Medium test (about 22 s): starts and kills twelve test processes of eight writers each.</para>
        /// </summary>
        [MediumFact]
        public void NodeAtomicWrite_KilledWriterLeavesWholeFiles()
        {
            string directoryPath_Root = NewNodeDirectory();
            try
            {
                for (int round = 0; round < 12; round++)
                {
                    int size = round % 4 == 0 ? 5000 : 10;
                    string directoryPath = Path.Combine(directoryPath_Root, round.ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(directoryPath);

                    KillWriter(directoryPath, size, TimeSpan.FromMilliseconds(Random.Shared.Next(50, 500)));
                    for (int writer = 0; writer < WriteLoopWriters; writer++)
                    {
                        AssertWholeFiles(Path.Combine(directoryPath, writer.ToString(CultureInfo.InvariantCulture)), size, round);
                    }
                }
            }
            finally
            {
                Directory.Delete(directoryPath_Root, true);
            }
        }

        private static Guid WriteLoopJobId(int index)
        {
            return new Guid(index + 1, 0, 0, new byte[8]);
        }

        // Starts the child fact in a test process of its own and kills that process tree while it writes.
        private static void KillWriter(string directoryPath, int size, TimeSpan timeSpan)
        {
            ProcessStartInfo processStartInfo = new("dotnet")
            {
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            processStartInfo.ArgumentList.Add("vstest");
            processStartInfo.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            processStartInfo.ArgumentList.Add("--Tests:" + typeof(Facts).FullName + "." + nameof(NodeAtomicWrite_WriteLoopChild));
            processStartInfo.Environment[WriteLoopDirectoryVariable] = directoryPath;
            processStartInfo.Environment[WriteLoopParentVariable] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            processStartInfo.Environment[WriteLoopSizeVariable] = size.ToString(CultureInfo.InvariantCulture);

            using Process process = new() { StartInfo = processStartInfo };
            List<string?> lines = [];
            process.OutputDataReceived += (sender, eventArgs) => { lock (lines) { lines.Add(eventArgs.Data); } };
            process.ErrorDataReceived += (sender, eventArgs) => { lock (lines) { lines.Add(eventArgs.Data); } };

            Process? process_Writer = null;
            Assert.True(process.Start());
            try
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                string path = Path.Combine(directoryPath, "writing");
                Stopwatch stopwatch = Stopwatch.StartNew();
                while (!File.Exists(path) && !process.HasExited && stopwatch.Elapsed < TimeSpan.FromSeconds(20))
                {
                    Thread.Sleep(20);
                }

                Assert.True(File.Exists(path), "The writing process did not start: " + string.Join('\n', lines));
                Thread.Sleep(timeSpan);

                process_Writer = Process.GetProcessById(int.Parse(DiGi.Node.UI.Query.FileText(path)!, CultureInfo.InvariantCulture));
                Assert.False(process_Writer.HasExited);
            }
            finally
            {
                process.Kill(true);
                Assert.True(process.WaitForExit(10000));
                if (process_Writer is not null)
                {
                    Assert.True(process_Writer.WaitForExit(10000));
                    process_Writer.Dispose();
                }
            }
        }

        private static void AssertWholeFiles(string directoryPath, int size, int round)
        {
            string path_Journal = Path.Combine(directoryPath, "journal.json");
            Assert.True(File.Exists(path_Journal), $"Round {round}: journal.json is missing.");
            Assert.IsType<JsonArray>(JsonNode.Parse(File.ReadAllText(path_Journal)));

            List<NodeJournalEntry> nodeJournalEntries = new NodeJobStore(directoryPath).Entries();
            Assert.Equal(WriteLoopEntries, nodeJournalEntries.Count);

            // Each write renews one entry, so a whole file holds 40 versions in a row.
            List<int> versions = [.. nodeJournalEntries.Select(x => x.LeaseSeconds).Order()];
            Assert.Equal(Enumerable.Range(versions[0], WriteLoopEntries), versions);

            string path_Outbox = Path.Combine(directoryPath, "outbox", WriteLoopOutboxJobId.ToString("D") + ".json");
            Assert.True(File.Exists(path_Outbox), $"Round {round}: the outbox file is missing.");

            NodeOutboxEntry nodeOutboxEntry = Assert.Single(new NodeOutboxStore(directoryPath).Entries());
            JsonNode jsonNode = JsonNode.Parse(nodeOutboxEntry.ResultJson!)!;
            Assert.Equal(WriteLoopEntries * size, jsonNode["padding"]!.GetValue<string>().Length);
            Assert.InRange(jsonNode["version"]!.GetValue<int>(), versions[^1] - 1, versions[^1]);
            Assert.False(Directory.Exists(Path.Combine(directoryPath, "outbox", "rejected")));
        }
    }
}
