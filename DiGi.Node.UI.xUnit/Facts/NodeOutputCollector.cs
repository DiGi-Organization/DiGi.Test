using DiGi.Core.Interfaces;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that objects and files arrive in the outbox with the id the server computes, also when they are packed into other parts, that an equal file is taken once, and that what an earlier run left is gone.
        /// </summary>
        [Fact]
        public void NodeOutputCollector_Collects()
        {
            using CollectHarness collectHarness = new();
            byte[] bytes_Random = new byte[300000];
            new Random(5).NextBytes(bytes_Random);
            byte[] bytes_Objects = CollectObjects(3);

            foreach (long partBytes in new long[] { 50000, 1000000 })
            {
                collectHarness.Add("models", 0, bytes_Objects);
                collectHarness.Add("tables", 0, bytes_Random, "a.csv");
                collectHarness.Add("tables", 1, [], "b.csv");
                collectHarness.Add("tables", 2, bytes_Random, "c.csv");
                collectHarness.Add("report", 0, [1], "Łódź.txt", "text/plain");
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(collectHarness.OutboxDirectory).FullName, "0.9.gz"), "old");

                NodeWorkerOutcome nodeWorkerOutcome = collectHarness.Collect(new NodeOutputCollector(CollectManifest(), collectHarness.OutboxDirectory) { PartBytes = partBytes });

                Assert.Equal((NodeOutboxKind.Complete, "{\"n\":1}", null), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.ResultJson, nodeWorkerOutcome.Message));
                List<NodeOutboxOutput> nodeOutboxOutputs = nodeWorkerOutcome.Outputs!;
                Assert.Equal(
                    [("models", NodeArtifactKind.Object, null, null), ("tables", NodeArtifactKind.File, "text/csv", "a.csv"), ("tables", NodeArtifactKind.File, "text/csv", "b.csv"), ("report", NodeArtifactKind.File, "text/plain", "Łódź.txt")],
                    nodeOutboxOutputs.Select(x => (x.Name, x.Kind, x.MediaType, x.FileName)));

                byte[][] bytes_Expected = [bytes_Objects, bytes_Random, [], [1]];
                for (int i = 0; i < 4; i++)
                {
                    Assert.Equal(DiGi.Node.Query.NodeArtifactContentResult(new MemoryStream(bytes_Expected[i]), nodeOutboxOutputs[i].Kind, [typeof(NodeSandboxObject).FullName!], null).Sha256, nodeOutboxOutputs[i].Sha256);
                    Assert.Equal(bytes_Expected[i], CollectContent(collectHarness.OutboxDirectory, i, nodeOutboxOutputs[i].PartCount));
                }

                Assert.Equal(partBytes == 50000, nodeOutboxOutputs[1].PartCount > 1);
                Assert.Equal(nodeOutboxOutputs.Sum(x => x.PartCount), Directory.GetFileSystemEntries(collectHarness.OutboxDirectory).Length);
                collectHarness.Clear();
            }
        }

        /// <summary>
        /// Verifies that a link at any level of the sandbox folder, a second name of a file, a folder in place of a file and a missing file fail the job, and that nothing of what they lead to reaches the outbox.
        /// </summary>
        [Fact]
        public void NodeOutputCollector_RefusesLinks()
        {
            using CollectHarness collectHarness = new();

            // The same tree outside of the sandbox, as a user's folder would be.
            string directory_Outside = Directory.CreateDirectory(Path.Combine(collectHarness.DirectoryPath, "outside")).FullName;
            string directory_OutsidePort = Directory.CreateDirectory(Path.Combine(directory_Outside, "outputs", "2")).FullName;
            File.WriteAllText(Path.Combine(directory_OutsidePort, "0"), "secret");
            string directory_Outputs = Path.Combine(collectHarness.SandboxDirectory, "outputs");

            Dictionary<string, Action> dictionary = new()
            {
                ["sandbox"] = () => Link("/J", collectHarness.SandboxDirectory, directory_Outside),
                ["outputs"] = () => Link("/J", directory_Outputs, Path.Combine(directory_Outside, "outputs")),
                ["port"] = () => Link("/J", Path.Combine(directory_Outputs, "2"), directory_OutsidePort),
                ["hard"] = () => Link("/H", Path.Combine(directory_Outputs, "2", "0"), Path.Combine(directory_OutsidePort, "0")),
                ["junction"] = () => Link("/J", Path.Combine(directory_Outputs, "2", "0"), directory_OutsidePort),
                ["folder"] = () => Directory.CreateDirectory(Path.Combine(directory_Outputs, "2", "0")),
                ["missing"] = () => Directory.CreateDirectory(Path.Combine(directory_Outputs, "2")),
            };

            // Only an account that may make them, or a Windows in developer mode, has links to files.
            string path_Probe = Path.Combine(collectHarness.DirectoryPath, "probe");
            try
            {
                File.CreateSymbolicLink(path_Probe, Path.Combine(directory_OutsidePort, "0"));
                dictionary["symbolic"] = () => File.CreateSymbolicLink(Path.Combine(Directory.CreateDirectory(Path.Combine(directory_Outputs, "2")).FullName, "0"), Path.Combine(directory_OutsidePort, "0"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            foreach ((string name, Action action) in dictionary)
            {
                collectHarness.Announce("report", 0, "a.txt", "text/plain");
                action();

                NodeWorkerOutcome nodeWorkerOutcome = collectHarness.Collect(new NodeOutputCollector(CollectManifest(), collectHarness.OutboxDirectory));

                Assert.True((NodeOutboxKind.Fail, NodeJobReason.OutputMismatch, "The output report has a file that is missing or a link.") == (nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason, nodeWorkerOutcome.Message), name + ": " + nodeWorkerOutcome.Message);
                Assert.Null(nodeWorkerOutcome.ResultJson);
                Assert.False(Directory.Exists(collectHarness.OutboxDirectory));
                collectHarness.Clear();
                Assert.Equal("secret", File.ReadAllText(Path.Combine(directory_OutsidePort, "0")));
            }
        }

        /// <summary>
        /// Verifies that outputs the manifest does not allow fail the job before anything is sent: their number, type, form, kind and name.
        /// </summary>
        [Fact]
        public void NodeOutputCollector_Mismatch()
        {
            using CollectHarness collectHarness = new();
            string good = Core.Convert.ToSystem_String((ISerializableObject)new NodeSandboxObject(1))!;
            Dictionary<string, Action> dictionary = new()
            {
                ["must hold exactly one element"] = () => { },
                ["has another kind"] = () => collectHarness.Add("report", 0, [1], "a.csv", "text/csv"),
                ["has a file name that is not allowed"] = () => collectHarness.Add("report", 0, [1], "..\\a.txt", "text/plain"),
                ["exactly one"] = () =>
                {
                    collectHarness.Add("report", 0, [1], "a.txt", "text/plain");
                    collectHarness.Add("report", 1, [2], "a.txt", "text/plain");
                },
                ["exactly one element"] = () => collectHarness.Add("model", 0, CollectObjects(2)),
                ["An element has a type that is not allowed"] = () => collectHarness.Add("models", 0, Encoding.UTF8.GetBytes("[" + good + ",{\"_type\":\"System.String,mscorlib\"}]")),
                ["not a JSON array"] = () => collectHarness.Add("models", 0, Encoding.UTF8.GetBytes(good)),
                ["not valid JSON"] = () => collectHarness.Add("models", 0, Encoding.UTF8.GetBytes("[" + good)),
                ["has another kind than"] = () => collectHarness.Add("models", 0, CollectObjects(1), "a.txt", "text/plain"),
                ["has another kind than the package"] = () => collectHarness.Add("models", 1, CollectObjects(1)),
            };

            foreach ((string text, Action action) in dictionary)
            {
                action();
                if (!collectHarness.Has("report") && text != "must hold exactly one element")
                {
                    collectHarness.Add("report", 0, [1], "a.txt", "text/plain");
                }

                NodeWorkerOutcome nodeWorkerOutcome = collectHarness.Collect(new NodeOutputCollector(CollectManifest(isModel: text == "exactly one element"), collectHarness.OutboxDirectory));

                Assert.True((nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason) == (NodeOutboxKind.Fail, NodeJobReason.OutputMismatch), text);
                Assert.Contains(text, nodeWorkerOutcome.Message, StringComparison.Ordinal);
                Assert.Null(nodeWorkerOutcome.Outputs);
                Assert.False(Directory.Exists(collectHarness.OutboxDirectory));
                collectHarness.Clear();
            }
        }

        /// <summary>
        /// Verifies each limit just inside and just outside: the size of one output unpacked and packed, the number of objects, and all outputs together.
        /// </summary>
        [Fact]
        public void NodeOutputCollector_Limits()
        {
            using CollectHarness collectHarness = new();
            byte[] bytes = new byte[100000];
            new Random(5).NextBytes(bytes);

            long stored = Outcome(1, x => x).Stored;
            Assert.InRange(stored, 100000, 101000);

            Assert.Null(Outcome(1, x => new NodeOutputCollector(x, collectHarness.OutboxDirectory) { ContentBytes = 100000 }).Reason);
            Assert.Equal(NodeJobReason.OutputLimitExceeded, Outcome(1, x => new NodeOutputCollector(x, collectHarness.OutboxDirectory) { ContentBytes = 99999 }).Reason);
            Assert.Null(Outcome(1, x => new NodeOutputCollector(x, collectHarness.OutboxDirectory) { StoredBytes = stored }).Reason);
            Assert.Equal(NodeJobReason.OutputLimitExceeded, Outcome(1, x => new NodeOutputCollector(x, collectHarness.OutboxDirectory) { StoredBytes = stored - 1 }).Reason);

            long stored_Two = Outcome(2, x => x).Stored;
            Assert.Null(Outcome(2, x => new NodeOutputCollector(x, collectHarness.OutboxDirectory) { OutputBytes = stored_Two }).Reason);
            Assert.Equal(NodeJobReason.OutputLimitExceeded, Outcome(2, x => new NodeOutputCollector(x, collectHarness.OutboxDirectory) { OutputBytes = stored_Two - 1 }).Reason);

            // An equal file is not sent, so it takes nothing of the limit.
            bytes[0] = 0;
            collectHarness.Add("tables", 0, bytes, "a.csv");
            collectHarness.Add("tables", 1, bytes, "a.csv");
            Assert.Single(collectHarness.Collect(new NodeOutputCollector(CollectManifest(isReport: false), collectHarness.OutboxDirectory) { OutputBytes = stored }).Outputs!);
            collectHarness.Clear();

            // The manifest allows 1 MiB.
            Assert.Null(Outcome(10, x => x).Reason);
            Assert.Equal(NodeJobReason.OutputLimitExceeded, Outcome(11, x => x).Reason);

            collectHarness.Add("models", 0, CollectObjects(3));
            collectHarness.Add("report", 0, [1], "a.txt", "text/plain");
            Assert.Equal(NodeOutboxKind.Complete, collectHarness.Collect(new NodeOutputCollector(CollectManifest(), collectHarness.OutboxDirectory) { ElementCount = 3 }).Kind);
            Assert.Equal(NodeOutboxKind.Fail, collectHarness.Collect(new NodeOutputCollector(CollectManifest(), collectHarness.OutboxDirectory) { ElementCount = 2 }).Kind);

            (NodeJobReason? Reason, long Stored) Outcome(int count, Func<PackageManifest, object> func)
            {
                for (int i = 0; i < count; i++)
                {
                    bytes[0] = (byte)i;
                    collectHarness.Add("tables", i, bytes, "a.csv");
                }

                PackageManifest packageManifest = CollectManifest(isReport: false);
                NodeWorkerOutcome nodeWorkerOutcome = collectHarness.Collect(func(packageManifest) as NodeOutputCollector ?? new NodeOutputCollector(packageManifest, collectHarness.OutboxDirectory));
                long stored_Outcome = Directory.Exists(collectHarness.OutboxDirectory) ? new DirectoryInfo(collectHarness.OutboxDirectory).GetFiles().Sum(x => x.Length) : 0;
                collectHarness.Clear();
                return (nodeWorkerOutcome.Kind == NodeOutboxKind.Complete ? null : nodeWorkerOutcome.Reason, stored_Outcome);
            }
        }

        /// <summary>
        /// Verifies the limits themselves with files of their real size: 1 GiB unpacked, 256 MiB packed and a million objects.
        /// </summary>
        [MediumFact]
        public void NodeOutputCollector_RealLimits()
        {
            using CollectHarness collectHarness = new();
            PackageManifest packageManifest = CollectManifest(isReport: false, outputMiB: 1024);

            foreach (int extra in new int[] { 0, 1 })
            {
                NodeJobReason nodeJobReason = extra == 0 ? NodeJobReason.Undefined : NodeJobReason.OutputLimitExceeded;

                string path = collectHarness.Add("tables", 0, [], "a.csv");
                using (FileStream fileStream = File.OpenWrite(path))
                {
                    fileStream.SetLength((1024L * 1024 * 1024) + extra);
                }

                Assert.Equal(nodeJobReason, collectHarness.Collect(new NodeOutputCollector(packageManifest, collectHarness.OutboxDirectory)).Reason);
                collectHarness.Clear();

                // Random bytes do not get smaller; the packing adds less than 1 MiB.
                path = collectHarness.Add("tables", 0, [], "a.csv");
                using (FileStream fileStream = File.OpenWrite(path))
                {
                    Random random = new(5);
                    byte[] bytes = new byte[1024 * 1024];
                    for (int i = 0; i < 255 + extra; i++)
                    {
                        random.NextBytes(bytes);
                        fileStream.Write(bytes);
                    }
                }

                NodeWorkerOutcome nodeWorkerOutcome = collectHarness.Collect(new NodeOutputCollector(packageManifest, collectHarness.OutboxDirectory));
                Assert.Equal(nodeJobReason, nodeWorkerOutcome.Reason);
                Assert.True(extra == 1 || nodeWorkerOutcome.Outputs![0].PartCount is 31 or 32);
                collectHarness.Clear();

                collectHarness.Add("models", 0, CollectObjects(1000000 + extra));
                Assert.Equal(extra == 0 ? NodeOutboxKind.Complete : NodeOutboxKind.Fail, collectHarness.Collect(new NodeOutputCollector(packageManifest, collectHarness.OutboxDirectory)).Kind);
                collectHarness.Clear();
            }
        }

        /// <summary>
        /// Verifies that a job stopped while its outputs are collected counts as canceled, that a full disk is named as the reason, and that both leave nothing.
        /// </summary>
        [Fact]
        public void NodeOutputCollector_Interrupted()
        {
            using CollectHarness collectHarness = new();
            collectHarness.Add("report", 0, new byte[200000], "a.txt", "text/plain");
            using CancellationTokenSource cancellationTokenSource = new();

            NodeWorkerOutcome nodeWorkerOutcome = collectHarness.Collect(
                new NodeOutputCollector(CollectManifest(), collectHarness.OutboxDirectory, () =>
                {
                    cancellationTokenSource.Cancel();
                    return true;
                }),
                cancellationTokenSource.Token);
            Assert.Equal((NodeOutboxKind.Canceled, NodeJobReason.Undefined, null), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason, nodeWorkerOutcome.ResultJson));
            Assert.False(Directory.Exists(collectHarness.OutboxDirectory));

            nodeWorkerOutcome = collectHarness.Collect(new NodeOutputCollector(CollectManifest(), collectHarness.OutboxDirectory, () => false));
            Assert.Equal((NodeOutboxKind.Fail, NodeJobReason.Crash, "DiskSpace"), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason, nodeWorkerOutcome.ErrorType));
            Assert.False(Directory.Exists(collectHarness.OutboxDirectory));

            // Many small files ask for the disk once, not each time.
            int count = 0;
            for (int i = 0; i < 100; i++)
            {
                collectHarness.Add("tables", i, [(byte)i], "a.csv");
            }

            Assert.Equal(NodeOutboxKind.Complete, collectHarness.Collect(new NodeOutputCollector(CollectManifest(), collectHarness.OutboxDirectory, () => ++count > 0)).Kind);
            Assert.InRange(count, 1, 5);

            // Files of 1 GiB that hold nothing would take minutes.
            for (int i = 0; i < 100; i++)
            {
                using FileStream fileStream = File.OpenWrite(collectHarness.Path_Table(i));
                fileStream.SetLength(1024L * 1024 * 1024);
            }

            nodeWorkerOutcome = collectHarness.Collect(new NodeOutputCollector(CollectManifest(), collectHarness.OutboxDirectory) { Timeout = TimeSpan.FromMilliseconds(200) });
            Assert.Equal((NodeOutboxKind.Fail, NodeJobReason.OutputLimitExceeded, "OutputTimeout"), (nodeWorkerOutcome.Kind, nodeWorkerOutcome.Reason, nodeWorkerOutcome.ErrorType));
            Assert.False(Directory.Exists(collectHarness.OutboxDirectory));
        }

        /// <summary>
        /// Verifies that parts that hit an error close their file, so that the folder can be deleted at once.
        /// </summary>
        [Fact]
        public void NodeOutputCollector_ClosesPartsAfterAnError()
        {
            using CollectHarness collectHarness = new();
            Directory.CreateDirectory(collectHarness.OutboxDirectory);
            byte[] bytes = new byte[300000];
            new Random(5).NextBytes(bytes);

            NodePartStream nodePartStream = new(collectHarness.OutboxDirectory, 0, 1000000, 1000000);
            nodePartStream.Write(bytes);

            // What it still holds cannot be written, as on a full disk.
            FailingStream failingStream = new();
            GZipStream gZipStream_Failing = new(failingStream, CompressionLevel.Optimal);
            gZipStream_Failing.Write(bytes.AsSpan(0, 100));
            failingStream.IsFull = true;
            typeof(NodePartStream).GetField("gZipStream", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(nodePartStream, gZipStream_Failing);

            nodePartStream.Dispose();
            Assert.True(DiGi.Node.UI.Modify.TryDeleteDirectory(collectHarness.OutboxDirectory));
        }

        /// <summary>
        /// Verifies that a folder is deleted although a job marked files and folders as read-only and took the rights on a folder from this account, and that a file behind a link keeps its mark.
        /// </summary>
        [Fact]
        public void NodeOutputCollector_DeletesWhatAJobProtects()
        {
            using CollectHarness collectHarness = new();
            string path_Outside = Path.Combine(Directory.CreateDirectory(Path.Combine(collectHarness.DirectoryPath, "outside")).FullName, "a");
            File.WriteAllText(path_Outside, "a");
            File.SetAttributes(path_Outside, FileAttributes.ReadOnly);

            string directory = Directory.CreateDirectory(Path.Combine(collectHarness.SandboxDirectory, "a")).FullName;
            Link("/J", Path.Combine(directory, "link"), Path.GetDirectoryName(path_Outside)!);
            File.WriteAllText(Path.Combine(directory, "b"), "b");
            File.SetAttributes(Path.Combine(directory, "b"), FileAttributes.ReadOnly);
            File.SetAttributes(directory, FileAttributes.ReadOnly);

            DirectoryInfo directoryInfo = Directory.CreateDirectory(Path.Combine(collectHarness.SandboxDirectory, "closed", "deep"));
            File.WriteAllText(Path.Combine(directoryInfo.FullName, "c"), "c");
            foreach (DirectoryInfo directoryInfo_Closed in new DirectoryInfo[] { directoryInfo, directoryInfo.Parent! })
            {
                System.Security.AccessControl.DirectorySecurity directorySecurity = new();
                directorySecurity.SetAccessRuleProtection(true, false);
                directoryInfo_Closed.SetAccessControl(directorySecurity);
            }

            Assert.Throws<UnauthorizedAccessException>(() => directoryInfo.Parent!.GetFiles());
            Assert.True(DiGi.Node.UI.Modify.TryDeleteDirectory(collectHarness.SandboxDirectory));
            Assert.False(Directory.Exists(collectHarness.SandboxDirectory));
            Assert.True(File.GetAttributes(path_Outside).HasFlag(FileAttributes.ReadOnly));
            File.SetAttributes(path_Outside, FileAttributes.Normal);
        }

        /// <summary>
        /// Verifies that a job that only hands over its outputs is not given up on battery, with little memory or to a user, nor killed after a cancel, that its result is kept, and that a cancel at the machine still ends it.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputCollector_IsNotInterrupted()
        {
            foreach (bool isAtMachine in new bool[] { false, true })
            {
                await using NodeJobHarness nodeJobHarness = new();
                (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
                fakeNodeWorker.IsCollecting = true;
                fakeNodeWorker.UsesGpu = true;

                // One after the other, because the first one that applies ends the look.
                nodeJobHarness.Settings = new() { OnlyWhenIdle = true, MinFreeMemoryGiB = 4 };
                nodeJobHarness.Machine.Idle = TimeSpan.Zero;
                await nodeJobHarness.AdvanceAsync(2);
                Assert.Empty(nodeJobHarness.Server.Of("abandon"));
                nodeJobHarness.Machine.Available = 1;
                await nodeJobHarness.AdvanceAsync(62);
                Assert.Empty(nodeJobHarness.Server.Of("abandon"));
                nodeJobHarness.Machine.OnBattery = true;
                nodeJobHarness.Machine.Battery = 1;
                await nodeJobHarness.AdvanceAsync(2);
                Assert.Empty(nodeJobHarness.Server.Of("abandon"));

                if (isAtMachine)
                {
                    nodeJobHarness.Manager.Cancel(fakeNodeJob.Id);
                }
                else
                {
                    nodeJobHarness.Manager.HandBack(fakeNodeJob.Id);
                }

                await nodeJobHarness.AdvanceAsync(15);
                Assert.Equal(isAtMachine, fakeNodeWorker.IsKilled);
                if (!isAtMachine)
                {
                    fakeNodeWorker.Complete();
                    await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded);
                }
            }
        }

        /// <summary>
        /// Verifies that a job whose waiting result cannot be read for a moment is not computed again, which would delete its outputs.
        /// </summary>
        [MediumFact]
        public async Task NodeOutboxStore_LockedEntryIsNotComputedAgain()
        {
            await using NodeJobHarness nodeJobHarness = new();
            await nodeJobHarness.TickAsync();
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            NodeOutboxStore nodeOutboxStore = new(nodeJobHarness.DirectoryPath);
            File.WriteAllText(Query.OutputPartPath(Directory.CreateDirectory(nodeOutboxStore.OutputDirectory(fakeNodeJob.Id)).FullName, 0, 1), "part");
            Assert.True(nodeOutboxStore.Write(new NodeOutboxEntry(fakeNodeJob.Id, Guid.NewGuid(), NodeOutboxKind.Complete, NodeJobReason.Undefined, "{}", null, null, null, nodeJobHarness.Clock.GetUtcNow(), [CollectOutput()])));

            using (new FileStream(nodeJobHarness.OutboxPath(fakeNodeJob.Id), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                nodeJobHarness.Offer();
                await nodeJobHarness.TickAsync();
                await nodeJobHarness.AdvanceAsync(2);
            }

            Assert.NotEmpty(nodeJobHarness.Server.Of("claim"));
            Assert.Empty(nodeJobHarness.Host.Workers);
            Assert.True(Directory.Exists(nodeOutboxStore.OutputDirectory(fakeNodeJob.Id)));
        }

        /// <summary>
        /// Verifies that the outputs share the fate of their entry: removed with it, set aside with it and deleted after 7 days, dropped when another end takes its place, and at the start only those without an entry are deleted.
        /// </summary>
        [Fact]
        public void NodeOutboxStore_Outputs()
        {
            string directory = NewNodeDirectory();
            try
            {
                NodeJobClock nodeJobClock = new();
                NodeOutboxStore nodeOutboxStore = new(directory, nodeJobClock);
                Guid[] jobIds = [.. Enumerable.Range(0, 5).Select(_ => Guid.NewGuid())];
                foreach (Guid jobId in jobIds)
                {
                    File.WriteAllText(Query.OutputPartPath(Directory.CreateDirectory(nodeOutboxStore.OutputDirectory(jobId)).FullName, 0, 1), "part");
                    if (jobId != jobIds[4])
                    {
                        Assert.True(nodeOutboxStore.Write(Entry(jobId, NodeOutboxKind.Complete, true)));
                    }
                }

                nodeOutboxStore.Clean();
                Assert.Equal([true, true, true, true, false], jobIds.Select(x => Directory.Exists(nodeOutboxStore.OutputDirectory(x))));

                nodeOutboxStore.Remove(jobIds[0]);
                nodeOutboxStore.Reject(jobIds[1]);
                Assert.True(nodeOutboxStore.Write(Entry(jobIds[2], NodeOutboxKind.Fail, false)));
                Assert.Equal([false, false, false, true, false], jobIds.Select(x => Directory.Exists(nodeOutboxStore.OutputDirectory(x))));

                string directory_Rejected = Path.Combine(directory, DirectoryName.Outbox, DirectoryName.Rejected, jobIds[1].ToString("D"));
                Assert.Equal("part", File.ReadAllText(Query.OutputPartPath(directory_Rejected, 0, 1)));

                // Refused a second time: the newer outputs take the place of the older ones.
                File.WriteAllText(Query.OutputPartPath(Directory.CreateDirectory(nodeOutboxStore.OutputDirectory(jobIds[1])).FullName, 0, 2), "new");
                Assert.True(nodeOutboxStore.Write(Entry(jobIds[1], NodeOutboxKind.Complete, true)));
                nodeOutboxStore.Reject(jobIds[1]);
                Assert.Equal("new", File.ReadAllText(Assert.Single(Directory.GetFiles(directory_Rejected))));

                nodeJobClock.Advance(TimeSpan.FromDays(6.9));
                nodeOutboxStore.Sweep();
                nodeOutboxStore.Clean();
                Assert.True(Directory.Exists(directory_Rejected));
                nodeJobClock.Advance(TimeSpan.FromDays(0.2));
                nodeOutboxStore.Sweep();
                Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(directory_Rejected)!));
                Assert.True(Directory.Exists(nodeOutboxStore.OutputDirectory(jobIds[3])));

                NodeOutboxEntry Entry(Guid jobId, NodeOutboxKind nodeOutboxKind, bool hasOutputs)
                {
                    return new NodeOutboxEntry(jobId, Guid.NewGuid(), nodeOutboxKind, NodeJobReason.Undefined, "{}", null, null, null, nodeJobClock.GetUtcNow(), hasOutputs ? [CollectOutput()] : null);
                }
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Verifies that a step with outputs is on the disk as a whole when it ends, that its end is not posted without them, and that another job is not held up by it.
        /// </summary>
        [MediumFact]
        public async Task NodeOutboxStore_OutputsWaitForTheirUpload()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            fakeNodeWorker.Complete(nodeOutboxOutputs: [CollectOutput()]);
            await nodeJobHarness.UntilAsync(() => File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));

            (FakeNodeJob fakeNodeJob_Other, FakeNodeWorker fakeNodeWorker_Other) = await nodeJobHarness.RunJobAsync();
            fakeNodeWorker_Other.Complete();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob_Other.Status == NodeJobStatus.Succeeded);

            Assert.Single(nodeJobHarness.Server.Of("complete"));
            Assert.Equal("abc", Assert.Single(Assert.Single(new NodeOutboxStore(nodeJobHarness.DirectoryPath).Entries()).Outputs!).Sha256);
        }

        private static void Link(string kind, string path, string path_Target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using Process process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", kind, path, path_Target]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }

        private static byte[] CollectContent(string directory, int index, int partCount)
        {
            using MemoryStream memoryStream = new();
            for (int i = 1; i <= partCount; i++)
            {
                using GZipStream gZipStream = new(File.OpenRead(Query.OutputPartPath(directory, index, i)), CompressionMode.Decompress);
                gZipStream.CopyTo(memoryStream);
            }

            return memoryStream.ToArray();
        }

        private static PackageManifest CollectManifest(bool isModel = false, bool isReport = true, int outputMiB = 1)
        {
            List<PackagePort> packagePorts =
            [
                new PackagePort("models", NodeArtifactKind.Object, PackagePortCount.Many, [typeof(NodeSandboxObject).FullName!], null),
                new PackagePort("tables", NodeArtifactKind.File, PackagePortCount.Many, null, ["text/csv"]),
            ];
            if (isReport)
            {
                packagePorts.Add(new PackagePort("report", NodeArtifactKind.File, PackagePortCount.One, null, ["text/html", "text/plain"]));
            }

            if (isModel)
            {
                packagePorts.Add(new PackagePort("model", NodeArtifactKind.Object, PackagePortCount.One, [typeof(NodeSandboxObject).FullName!], null));
            }

            return new PackageManifest(
                "digi.test",
                "1.0.0",
                PackageTrust.System,
                PackageKind.Step,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("Step.dll", "A.Step"),
                null,
                NodeSandboxMode.Lpac,
                "{}",
                [new PackageFile("lib/Step.dll", new string('0', 64), 1)],
                new PackageExecution(true, true, 5, false),
                null,
                new PackageResources(1, 0, 1),
                new PackageLimits(60, 512, null, outputMiB),
                packagePorts_Output: packagePorts);
        }

        private static byte[] CollectObjects(int count)
        {
            string text = Core.Convert.ToSystem_String((ISerializableObject)new NodeSandboxObject(1))!;
            return Encoding.UTF8.GetBytes(string.Concat("[", string.Join(",", Enumerable.Repeat(text, count)), "]"));
        }

        private static NodeOutboxOutput CollectOutput()
        {
            return new NodeOutboxOutput("tables", NodeArtifactKind.File, "abc", "text/csv", "a.csv", 2);
        }

        /// <summary>
        /// A disk that is full from a moment on.
        /// </summary>
        private sealed class FailingStream : MemoryStream
        {
            public bool IsFull { get; set; }

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (IsFull)
                {
                    throw new IOException("There is not enough space on the disk.");
                }

                base.Write(buffer, offset, count);
            }
        }

        /// <summary>
        /// A sandbox folder as the worker leaves it, and an outbox beside it.
        /// </summary>
        private sealed class CollectHarness : IDisposable
        {
            private static readonly string[] names = ["models", "tables", "report", "model"];

            private readonly List<NodeWorkerMessage> nodeWorkerMessages = [];

            public string DirectoryPath { get; } = Directory.CreateTempSubdirectory("digi-node-").FullName;

            public string OutboxDirectory => Path.Combine(DirectoryPath, "outbox", "a");

            public string SandboxDirectory => Path.Combine(DirectoryPath, "sandbox");

            public string Add(string name, int id, byte[] bytes, string? fileName = null, string? mediaType = null)
            {
                Announce(name, id, fileName, mediaType ?? (fileName is null ? null : "text/csv"));
                string directory = Path.Combine(SandboxDirectory, "outputs", Array.IndexOf(names, name).ToString(CultureInfo.InvariantCulture));
                string result = Path.Combine(Directory.CreateDirectory(directory).FullName, id.ToString(CultureInfo.InvariantCulture));
                File.WriteAllBytes(result, bytes);
                return result;
            }

            public void Announce(string name, int id, string? fileName, string? mediaType)
            {
                nodeWorkerMessages.Add(new NodeWorkerMessage() { NodeWorkerMessageType = NodeWorkerMessageType.Output, Name = name, Id = id, FileName = fileName, MediaType = mediaType });
            }

            public void Clear()
            {
                nodeWorkerMessages.Clear();
                Assert.True(DiGi.Node.UI.Modify.TryDeleteDirectory(SandboxDirectory, 10));
                Assert.True(DiGi.Node.UI.Modify.TryDeleteDirectory(OutboxDirectory, 10));
            }

            public NodeWorkerOutcome Collect(NodeOutputCollector nodeOutputCollector, CancellationToken cancellationToken = default)
            {
                return nodeOutputCollector.Collect(SandboxDirectory, nodeWorkerMessages, new NodeWorkerOutcome(NodeOutboxKind.Complete, NodeJobReason.Undefined, "{\"n\":1}", null, null, null), cancellationToken);
            }

            public void Dispose()
            {
                DiGi.Node.UI.Modify.TryDeleteDirectory(DirectoryPath, 10);
            }

            public string Path_Table(int id)
            {
                return Path.Combine(SandboxDirectory, "outputs", "1", id.ToString(CultureInfo.InvariantCulture));
            }

            public bool Has(string name)
            {
                return nodeWorkerMessages.Exists(x => x.Name == name);
            }
        }
    }
}
