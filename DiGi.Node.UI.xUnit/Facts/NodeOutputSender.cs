using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that every output arrives whole before the end of its job, that the claim is renewed meanwhile, that a long upload holds up neither another result nor a new job, and that nothing stays behind.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_DeliversBesideTheLoop()
        {
            await using NodeJobHarness nodeJobHarness = new();
            TaskCompletionSource taskCompletionSource = nodeJobHarness.Server.Hold("part");
            (FakeNodeJob fakeNodeJob, List<byte[]> contents) = await RunStepAsync(nodeJobHarness, 2, 1);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("part").Count == 1);
            Assert.True(nodeJobHarness.Manager.IsSending);

            (FakeNodeJob fakeNodeJob_Other, FakeNodeWorker fakeNodeWorker_Other) = await nodeJobHarness.RunJobAsync();
            fakeNodeWorker_Other.Complete();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob_Other.Status == NodeJobStatus.Succeeded);

            await nodeJobHarness.AdvanceAsync(180);
            Assert.Equal((NodeJobStatus.Running, 0), (fakeNodeJob.Status, fakeNodeJob.LeaseExpiries));
            Assert.DoesNotContain(nodeJobHarness.Server.Of("complete"), x => x.JobId == fakeNodeJob.Id);

            taskCompletionSource.SetResult();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded);
            await nodeJobHarness.UntilAsync(() => !File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));

            Assert.Equal(contents, fakeNodeJob.Uploads.Values.OrderBy(x => x.Request.OutputName, StringComparer.Ordinal).SelectMany(x => x.Parts.Values));
            Assert.All(fakeNodeJob.Uploads.Values, x => Assert.Equal((NodeArtifactKind.File, "text/csv", "a.csv"), (x.Request.Kind, x.Request.MediaType, x.Request.FileName)));
            Assert.False(nodeJobHarness.Manager.IsSending);
            Assert.False(Directory.Exists(new NodeOutboxStore(nodeJobHarness.DirectoryPath).OutputDirectory(fakeNodeJob.Id)));
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());

            int count = nodeJobHarness.Server.Of("progress").Count;
            await nodeJobHarness.AdvanceAsync(30);
            Assert.Equal(count, nodeJobHarness.Server.Of("progress").Count);
        }

        /// <summary>
        /// Verifies that an upload survives a lost request, a lost answer and a refusal that says nothing about it, at every step of the way, without sending what the server has.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_RetriesEveryRequest()
        {
            foreach (string verb in new string[] { "deliver", "uploads", "part", "commit", "complete" })
            {
                await using NodeJobHarness nodeJobHarness = new();

                // Such as the page of a captive portal.
                nodeJobHarness.Server.Fault(verb, FakeNodeFault.Refuse, status: 200);
                nodeJobHarness.Server.Fault(verb, FakeNodeFault.Drop);
                nodeJobHarness.Server.Fault(verb, FakeNodeFault.Lose);
                nodeJobHarness.Server.Fault(verb, FakeNodeFault.Refuse, status: 500);
                nodeJobHarness.Server.Fault(verb, FakeNodeFault.Refuse, status: 429, retryAfter: TimeSpan.FromSeconds(3));
                (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1, 2);
                await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded, verb, 120);

                Assert.Equal((verb == "uploads" ? 3 : 2, 2), (fakeNodeJob.Uploads.Count, fakeNodeJob.Uploads.Values.Count(x => x.IsCommitted)));
                Assert.Equal(verb == "part" ? 8 : 3, nodeJobHarness.Server.Of("part").Count);
                Assert.Equal(0, fakeNodeJob.LeaseExpiries);
            }
        }

        /// <summary>
        /// Verifies what each refusal leads to: a new token, the same part, the same parts or the output again, always without the outputs that are there.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_GoesOnAfterARefusal()
        {
            (string Verb, int Status, string? Code, int Refusals, string Verbs)[] rows =
            [
                ("part", 401, null, 1, "deliver uploads part commit uploads part deliver part part commit"),
                ("part", 400, null, 3, "deliver uploads part commit uploads part part part part part commit"),
                ("part", 400, null, 2, "deliver uploads part commit uploads part part part part commit"),
                ("part", 404, null, 4, "deliver uploads part commit uploads part uploads part uploads part uploads part uploads part part commit"),
                ("commit", 409, NodeErrorCode.Conflict, 1, "deliver uploads part commit uploads part part commit part part commit"),
                ("commit", 400, NodeErrorCode.InvalidRequest, 2, "deliver uploads part commit uploads part part commit uploads part part commit uploads part part commit")
            ];

            foreach ((string verb, int status, string? code, int refusals, string verbs) in rows)
            {
                await using NodeJobHarness nodeJobHarness = new();
                Refuse(nodeJobHarness, verb, status, code, refusals);
                (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1, 2);
                await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded, verb + status, 200);

                string verbs_Sent = string.Join(' ', nodeJobHarness.Server.Verbs().Where(x => x is "deliver" or "uploads" or "part" or "commit"));
                Assert.Equal(verbs, verbs_Sent);
            }
        }

        /// <summary>
        /// Verifies that outputs the server cannot take fail the job with the reason of the server and leave nothing on the disk, and that a job is never called finished without them.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_FailsTheJob()
        {
            (string Verb, int Status, string? Code, NodeJobReason NodeJobReason)[] rows =
            [
                ("uploads", 409, NodeErrorCode.QuotaExceeded, NodeJobReason.QuotaExceeded),
                ("part", 409, NodeErrorCode.OutputLimitExceeded, NodeJobReason.OutputLimitExceeded),
                ("part", 413, NodeErrorCode.PayloadTooLarge, NodeJobReason.OutputLimitExceeded),
                ("commit", 400, NodeErrorCode.InvalidRequest, NodeJobReason.OutputMismatch)
            ];

            foreach ((string verb, int status, string? code, NodeJobReason nodeJobReason) in rows)
            {
                await using NodeJobHarness nodeJobHarness = new();
                Refuse(nodeJobHarness, verb, status, code, int.MaxValue);
                (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1, 2);
                await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Failed, verb + status, 200);
                await nodeJobHarness.UntilAsync(() => !File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));

                Assert.Equal(nodeJobReason, fakeNodeJob.Reason);
                Assert.Equal("Refused.", new NodeJobFailRequest(Assert.Single(nodeJobHarness.Server.Of("fail")).Body.DeepClone() as JsonObject).Message);
                Assert.Empty(nodeJobHarness.Server.Of("complete"));
                Assert.False(Directory.Exists(new NodeOutboxStore(nodeJobHarness.DirectoryPath).OutputDirectory(fakeNodeJob.Id)));
                Assert.Empty(nodeJobHarness.Manager.HeldJobs());
            }
        }

        /// <summary>
        /// Verifies that a job the server takes nothing for anymore is set aside with its files, and that this ends its claim here.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_RefusedJobIsSetAside()
        {
            await using NodeJobHarness nodeJobHarness = new();
            Refuse(nodeJobHarness, "deliver", 409, null, int.MaxValue);
            (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1);
            await nodeJobHarness.UntilAsync(() => File.Exists(nodeJobHarness.RejectedPath(fakeNodeJob.Id)));

            Assert.True(File.Exists(Query.OutputPartPath(Path.ChangeExtension(nodeJobHarness.RejectedPath(fakeNodeJob.Id), null), 0, 1)));
            Assert.Empty(nodeJobHarness.Server.Of("complete"));
            Assert.Empty(nodeJobHarness.Manager.HeldJobs());
            Assert.False(nodeJobHarness.Manager.IsSending);
        }

        /// <summary>
        /// Verifies that a tray that starts again goes on with the same upload at the next part, and that an end the server accepted just before a crash is not set aside.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_GoesOnAfterARestart()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Server.Arriving = x => nodeJobHarness.Server.Offline |= x.Verb == "part" && x.Number == 2;
            (FakeNodeJob fakeNodeJob, List<byte[]> contents) = await RunStepAsync(nodeJobHarness, 3);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Offline);
            nodeJobHarness.Manager.Dispose();
            nodeJobHarness.Server.Arriving = null;
            nodeJobHarness.Server.Offline = false;
            nodeJobHarness.Server.Requests.Clear();

            // The answer to the end is lost, and the tray crashes before it asks again.
            nodeJobHarness.Server.Fault("complete", FakeNodeFault.Lose);
            nodeJobHarness.Restart();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded);
            Assert.Equal([2, 3], nodeJobHarness.Server.Of("part").Select(x => x.Number));
            Assert.Equal(contents, Assert.Single(fakeNodeJob.Uploads.Values).Parts.Values);
            nodeJobHarness.Manager.Dispose();
            Assert.True(File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));

            nodeJobHarness.Restart();
            await nodeJobHarness.UntilAsync(() => !File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
            Assert.False(File.Exists(nodeJobHarness.RejectedPath(fakeNodeJob.Id)));
            Assert.Equal(2, nodeJobHarness.Server.Of("part").Count);
        }

        /// <summary>
        /// Verifies that a server without space gets the outputs later: the claim is kept for as long as it takes, the token is asked for again before it ends, and the job runs once.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_WaitsForSpace()
        {
            await using NodeJobHarness nodeJobHarness = new();
            bool isFull = true;
            nodeJobHarness.Server.Override = x => isFull && x.Verb == "part" && x.Token == nodeJobHarness.Server.Jobs[x.JobId].DeliveryToken ? JsonAnswer(503, new NodeErrorResult(NodeErrorCode.StorageFull, "No."), TimeSpan.FromSeconds(30)) : null;
            (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("part").Count > 0);
            for (int i = 0; i < 240; i++)
            {
                nodeJobHarness.Clock.Advance(TimeSpan.FromSeconds(5));
                await nodeJobHarness.SettleAsync();
            }

            Assert.Equal((NodeJobStatus.Running, 0), (fakeNodeJob.Status, fakeNodeJob.LeaseExpiries));
            Assert.InRange(nodeJobHarness.Server.Of("part").Count, 15, 41);

            isFull = false;
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded, seconds: 120);
            Assert.Equal(2, nodeJobHarness.Server.Of("deliver").Count);
            Assert.DoesNotContain(nodeJobHarness.Server.Requests, x => x.Status == 401);
            Assert.Equal(1, fakeNodeJob.Attempts);
        }

        /// <summary>
        /// Verifies that a job that was interrupted while its outputs wait is taken back with the same claim, and that outputs are delivered late when it cannot be.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_TakesTheJobBack()
        {
            foreach (NodeJobStatus nodeJobStatus in new NodeJobStatus[] { NodeJobStatus.Interrupted, NodeJobStatus.Expired })
            {
                await using NodeJobHarness nodeJobHarness = new();
                bool isFull = true;
                nodeJobHarness.Server.Override = x => isFull && x.Verb == "part" ? JsonAnswer(503, new NodeErrorResult(NodeErrorCode.StorageFull, "No.")) : null;
                (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1);
                await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("part").Count > 0);
                Guid claimId = fakeNodeJob.ClaimId;
                fakeNodeJob.Status = nodeJobStatus;
                await nodeJobHarness.AdvanceAsync(65);

                NodeJobResumeRequest nodeJobResumeRequest = new(Assert.Single(nodeJobHarness.Server.Of("resume")).Body.DeepClone() as JsonObject);
                Assert.Equal((claimId, true), (nodeJobResumeRequest.ClaimId, nodeJobResumeRequest.WorkerAlive));
                Assert.Equal(nodeJobStatus == NodeJobStatus.Interrupted ? NodeJobStatus.Running : NodeJobStatus.Expired, fakeNodeJob.Status);

                isFull = false;
                await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded, seconds: 120);
                Assert.Equal(claimId, fakeNodeJob.ClaimId);
            }
        }

        /// <summary>
        /// Verifies that the server is asked about outputs sent long ago, because it deletes those of an ended job after a day, that only what it lost is sent again, and that fresh ones are not asked about.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_SendsOldOutputsAgain()
        {
            foreach ((NodeJobStatus nodeJobStatus, int hours, bool isSwept, int parts, int commits) in new (NodeJobStatus, int, bool, int, int)[] { (NodeJobStatus.Expired, 13, true, 1, 5), (NodeJobStatus.Expired, -1, true, 1, 5), (NodeJobStatus.Expired, 11, true, 0, 0), (NodeJobStatus.Running, 13, false, 0, 2), (NodeJobStatus.Succeeded, 13, false, 0, 0) })
            {
                await using NodeJobHarness nodeJobHarness = new();
                nodeJobHarness.Server.Fault("complete", FakeNodeFault.Drop, 100);
                (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1, 2);
                await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("complete").Count > 0);
                nodeJobHarness.Manager.Dispose();
                if (isSwept)
                {
                    fakeNodeJob.Uploads.Remove(fakeNodeJob.Uploads.Single(x => x.Value.Request.OutputName == "output0").Key);
                }

                string path = Path.Combine(new NodeOutboxStore(nodeJobHarness.DirectoryPath).OutputDirectory(fakeNodeJob.Id), "upload.json");
                NodeOutboxUpload nodeOutboxUpload = new(JsonNode.Parse(File.ReadAllText(path)) as JsonObject);
                Assert.Equal(nodeJobHarness.Clock.GetUtcNow(), nodeOutboxUpload.CommittedAt!.Value, TimeSpan.FromSeconds(5));
                File.WriteAllText(path, new NodeOutboxUpload(nodeOutboxUpload.NodeOutboxTransfers, nodeJobHarness.Clock.GetUtcNow() - TimeSpan.FromHours(hours)).ToJsonObject()!.ToJsonString());

                fakeNodeJob.Status = nodeJobStatus;
                nodeJobHarness.Server.Requests.Clear();
                nodeJobHarness.Restart();
                await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("complete").Count > 0);
                Assert.Equal((parts, commits), (nodeJobHarness.Server.Of("part").Count, nodeJobHarness.Server.Of("commit").Count));

                // A result the server took just before a crash gets no token anymore; it is repeated, not set aside.
                Assert.False(File.Exists(nodeJobHarness.RejectedPath(fakeNodeJob.Id)));
            }
        }

        /// <summary>
        /// Verifies that a job does not end well without an output the server deleted while the next one was on its way.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_SweptWhileOthersTravel()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Server.Arriving = x => nodeJobHarness.Server.Offline |= x.Verb == "part" && x.Number == 2;
            (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1, 2);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Offline);
            fakeNodeJob.Status = NodeJobStatus.Expired;
            fakeNodeJob.Uploads.Clear();
            nodeJobHarness.Clock.Advance(TimeSpan.FromHours(30));
            nodeJobHarness.Server.Arriving = null;
            nodeJobHarness.Server.Offline = false;
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status is NodeJobStatus.Succeeded or NodeJobStatus.Failed, seconds: 200);
            Assert.Equal((NodeJobStatus.Succeeded, 2), (fakeNodeJob.Status, fakeNodeJob.Uploads.Count));
        }

        /// <summary>
        /// Verifies that outputs the server finds incomplete are kept aside, that an entry another program holds is not posted again and again, that only a moving upload keeps the computer awake, and that no upload holds back an update.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_ReviewRules()
        {
            await using NodeJobHarness nodeJobHarness = new();
            bool isFull = true;
            nodeJobHarness.Server.Override = x => isFull && x.Verb == "part" ? JsonAnswer(503, new NodeErrorResult(NodeErrorCode.StorageFull, "No.")) : null;
            (FakeNodeJob fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("part").Count > 0);
            await nodeJobHarness.UntilAsync(() => !nodeJobHarness.Manager.IsRunning);
            Assert.Equal((true, false), (nodeJobHarness.Manager.IsKeepAwakeWanted, nodeJobHarness.Manager.IsResultWaiting));
            nodeJobHarness.Clock.Advance(TimeSpan.FromMinutes(11));
            Assert.Equal((true, false), (nodeJobHarness.Manager.IsSending, nodeJobHarness.Manager.IsKeepAwakeWanted));

            // The package has an output the tray did not see.
            fakeNodeJob.Status = NodeJobStatus.Running;
            fakeNodeJob.OutputCount = 2;
            using (new FileStream(nodeJobHarness.OutboxPath(fakeNodeJob.Id), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                isFull = false;
                await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Failed, seconds: 120);
                int count = nodeJobHarness.Server.Of("complete").Count;
                await nodeJobHarness.AdvanceAsync(120);
                Assert.InRange(nodeJobHarness.Server.Of("complete").Count - count, 1, 25);
            }

            await nodeJobHarness.UntilAsync(() => File.Exists(nodeJobHarness.RejectedPath(fakeNodeJob.Id)), seconds: 120);

            // The same without another program in the way.
            (fakeNodeJob, _) = await RunStepAsync(nodeJobHarness, 1);
            fakeNodeJob.OutputCount = 2;
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Failed);
            await nodeJobHarness.UntilAsync(() => !File.Exists(nodeJobHarness.OutboxPath(fakeNodeJob.Id)));
            Assert.True(File.Exists(Query.OutputPartPath(Path.ChangeExtension(nodeJobHarness.RejectedPath(fakeNodeJob.Id), null), 0, 1)));
        }

        /// <summary>
        /// Verifies that a result whose end the server does not take for an hour is looked at again, and then not sent twice.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_LooksAgainAfterAnHour()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Server.Override = x => x.Verb == "complete" ? JsonAnswer(503, new NodeErrorResult(null, "No."), TimeSpan.FromMinutes(59)) : null;
            await RunStepAsync(nodeJobHarness, 1);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("complete").Count > 0);
            int count = nodeJobHarness.Server.Of("progress").Count;
            nodeJobHarness.Clock.Advance(TimeSpan.FromMinutes(61));
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Server.Of("complete").Count > 1);
            Assert.True(nodeJobHarness.Server.Of("progress").Count > count);
            Assert.Single(nodeJobHarness.Server.Of("part"));
        }

        /// <summary>
        /// Verifies that two parts at most travel at once, while every waiting job keeps its claim.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_TwoAtOnce()
        {
            await using NodeJobHarness nodeJobHarness = new();
            TaskCompletionSource taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeJobHarness.Server.PartGate = taskCompletionSource;
            List<FakeNodeJob> fakeNodeJobs = [];
            for (int i = 0; i < 4; i++)
            {
                fakeNodeJobs.Add((await RunStepAsync(nodeJobHarness, 2)).FakeNodeJob);
            }

            await nodeJobHarness.AdvanceAsync(150);
            Assert.Equal(2, nodeJobHarness.Server.MostParts);
            Assert.All(fakeNodeJobs, x => Assert.Equal((NodeJobStatus.Running, 0), (x.Status, x.LeaseExpiries)));

            taskCompletionSource.SetResult();
            await nodeJobHarness.UntilAsync(() => fakeNodeJobs.TrueForAll(x => x.Status == NodeJobStatus.Succeeded));
            Assert.Equal(2, nodeJobHarness.Server.MostParts);
            Assert.All(fakeNodeJobs, x => Assert.Equal(1, x.Attempts));
        }

        /// <summary>
        /// Verifies that waiting outputs that fill the disk space of the settings stop new jobs, also in the words of the window, until they are delivered. Refused ones do not count.
        /// </summary>
        [MediumFact]
        public async Task NodeOutputSender_FullOutboxTakesNoJob()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Settings = new NodeSettingOptions() { MaxDataDiskGiB = 1 };
            NodeOutboxStore nodeOutboxStore = new(nodeJobHarness.DirectoryPath);
            string directory_Rejected = Path.Combine(nodeJobHarness.DirectoryPath, UI.Constants.DirectoryName.Outbox, UI.Constants.DirectoryName.Rejected, Guid.NewGuid().ToString("D"));
            Fill(directory_Rejected);
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            Guid jobId = Guid.NewGuid();
            Assert.True(nodeOutboxStore.Write(new NodeOutboxEntry(jobId, Guid.NewGuid(), NodeOutboxKind.Complete, NodeJobReason.Undefined, "{}", null, null, null, nodeJobHarness.Clock.GetUtcNow(), [CollectOutput()])));
            Fill(nodeOutboxStore.OutputDirectory(jobId));
            nodeJobHarness.Server.Fault("deliver", FakeNodeFault.Drop, 1000);

            nodeJobHarness.Offer();
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Empty(nodeJobHarness.Server.Of("claim"));
            Assert.Equal((NodeState.Busy, NodeBusyReason.BudgetFull), nodeJobHarness.Manager.Activity(NodeState.Idle, NodeBusyReason.Undefined));

            nodeOutboxStore.Remove(jobId);
            nodeJobHarness.Offer();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Running);

            static void Fill(string directory)
            {
                using FileStream fileStream = File.Create(Path.Combine(Directory.CreateDirectory(directory).FullName, "0.1.gz"));

                // Nothing is written, so no disk is used for long.
                fileStream.SetLength(1024L * 1024 * 1024);
            }
        }

        // The server refuses so many requests of a kind once the first output is there, or all of them.
        private static void Refuse(NodeJobHarness nodeJobHarness, string verb, int status, string? code, int count)
        {
            nodeJobHarness.Server.Override = x =>
            {
                if (x.Verb != verb || (count != int.MaxValue && !nodeJobHarness.Server.Jobs[x.JobId].Uploads.Values.Any(y => y.IsCommitted)))
                {
                    return null;
                }

                return count == int.MaxValue || count-- > 0 ? JsonAnswer(status, new NodeErrorResult(code, "Refused.")) : null;
            };
        }

        // Runs a step that gives outputs of so many parts, until its result is in the outbox.
        private static async Task<(FakeNodeJob FakeNodeJob, List<byte[]> Contents)> RunStepAsync(NodeJobHarness nodeJobHarness, params int[] partCounts)
        {
            (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync(x => x.OutputCount = partCounts.Length);
            string directory = Directory.CreateDirectory(new NodeOutboxStore(nodeJobHarness.DirectoryPath).OutputDirectory(fakeNodeJob.Id)).FullName;
            List<byte[]> contents = [];
            List<NodeOutboxOutput> nodeOutboxOutputs = [];
            for (int i = 0; i < partCounts.Length; i++)
            {
                nodeOutboxOutputs.Add(new NodeOutboxOutput("output" + i, NodeArtifactKind.File, "sha" + i, "text/csv", "a.csv", partCounts[i]));
                for (int j = 1; j <= partCounts[i]; j++)
                {
                    // Not text, as real parts are not.
                    byte[] bytes = [31, 139, 255, (byte)i, (byte)j, .. new byte[100]];
                    contents.Add(bytes);
                    File.WriteAllBytes(Query.OutputPartPath(directory, i, j), bytes);
                }
            }

            fakeNodeWorker.Complete(nodeOutboxOutputs: nodeOutboxOutputs);
            return (fakeNodeJob, contents);
        }
    }
}
