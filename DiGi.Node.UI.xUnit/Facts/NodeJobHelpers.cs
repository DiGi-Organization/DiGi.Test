using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A clock a fact moves by hand: the wall clock, the monotonic clock and every timer made from it, so that the delays of the tray pass only when the fact says so.
        /// </summary>
        private sealed class NodeJobClock : TimeProvider
        {
            private readonly Lock @lock = new();

            private readonly List<NodeJobTimer> timers = [];

            private long timestamp = TimeSpan.TicksPerDay;

            private DateTimeOffset utcNow = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

            private long version;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            /// <summary>Changes whenever a timer is made or set, so a fact can tell that the tray is still busy.</summary>
            public long Version => Interlocked.Read(ref version);

            public override long GetTimestamp()
            {
                return Interlocked.Read(ref timestamp);
            }

            public override DateTimeOffset GetUtcNow()
            {
                lock (@lock)
                {
                    return utcNow;
                }
            }

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                NodeJobTimer result = new(this, callback, state);
                lock (@lock)
                {
                    timers.Add(result);
                }

                result.Change(dueTime, period);

                return result;
            }

            /// <summary>Moves the time on and fires what became due.</summary>
            public void Advance(TimeSpan timeSpan)
            {
                List<NodeJobTimer> due = [];
                lock (@lock)
                {
                    utcNow += timeSpan;
                    Interlocked.Add(ref timestamp, timeSpan.Ticks);

                    foreach (NodeJobTimer nodeJobTimer in timers)
                    {
                        if (nodeJobTimer.DueAt is long dueAt && dueAt <= GetTimestamp())
                        {
                            nodeJobTimer.DueAt = null;
                            due.Add(nodeJobTimer);
                        }
                    }
                }

                due.ForEach(x => x.Fire());
            }

            private sealed class NodeJobTimer : ITimer
            {
                private readonly TimerCallback callback;

                private readonly NodeJobClock nodeJobClock;

                private readonly object? state;

                public NodeJobTimer(NodeJobClock nodeJobClock, TimerCallback callback, object? state)
                {
                    this.nodeJobClock = nodeJobClock;
                    this.callback = callback;
                    this.state = state;
                }

                public long? DueAt { get; set; }

                public bool Change(TimeSpan dueTime, TimeSpan period)
                {
                    lock (nodeJobClock.@lock)
                    {
                        DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : nodeJobClock.GetTimestamp() + dueTime.Ticks;
                    }

                    Interlocked.Increment(ref nodeJobClock.version);

                    return true;
                }

                public void Dispose()
                {
                    lock (nodeJobClock.@lock)
                    {
                        DueAt = null;
                        nodeJobClock.timers.Remove(this);
                    }
                }

                public ValueTask DisposeAsync()
                {
                    Dispose();
                    return ValueTask.CompletedTask;
                }

                public void Fire()
                {
                    ThreadPool.QueueUserWorkItem(_ => callback(state));
                }
            }
        }

        /// <summary>
        /// One job as the fake server holds it.
        /// </summary>
        private sealed class FakeNodeJob
        {
            public Guid Id { get; set; } = Guid.NewGuid();

            public Guid ClaimId { get; set; }

            public Guid PreviousClaimId { get; set; }

            /// <summary>Whether the claim made by the last restart-resume has posted anything.</summary>
            public bool ClaimUsed { get; set; }

            public NodeJobStatus Status { get; set; } = NodeJobStatus.Queued;

            public NodeJobReason Reason { get; set; }

            public bool Idempotent { get; set; } = true;

            public int Attempts { get; set; }

            public int MaxAttempts { get; set; } = 5;

            public int LeaseSeconds { get; set; } = 120;

            public int ResumeLimitSeconds { get; set; } = 86400;

            public int Threads { get; set; } = 1;

            public int MemoryMiB { get; set; } = 128;

            public string? CheckpointJson { get; set; }

            public int CheckpointSeq { get; set; }

            public string? ResultJson { get; set; }

            public DateTimeOffset LeaseExpiresAt { get; set; }

            /// <summary>How often the server took the job away because the lease was not renewed.</summary>
            public int LeaseExpiries { get; set; }

            /// <summary>How often each transition changed the job; a repeat is not counted.</summary>
            public Dictionary<string, int> Applied { get; } = [];

            public List<string> LogLines { get; } = [];

            /// <summary>The outputs a step must give; without all of them its end is a mismatch.</summary>
            public int OutputCount { get; set; }

            public string? DeliveryToken { get; set; }

            public DateTimeOffset DeliveryTokenExpiresAt { get; set; }

            public Dictionary<Guid, FakeNodeUpload> Uploads { get; } = [];

            /// <summary>The token that is valid now: a claim, a resume and every progress post replace it.</summary>
            public string? Token { get; private set; }

            public string NewToken()
            {
                Token = "digi_job_" + Guid.NewGuid().ToString("N");
                return Token;
            }

            public int AppliedCount(string verb)
            {
                return Applied.GetValueOrDefault(verb);
            }

            public void Apply(string verb)
            {
                Applied[verb] = AppliedCount(verb) + 1;
            }
        }

        /// <summary>
        /// One request that reached the fake network.
        /// </summary>
        private sealed record FakeNodeRequest(string Verb, Guid JobId, JsonObject Body, DateTimeOffset At)
        {
            public Guid UploadId { get; init; }

            public int Number { get; init; }

            public byte[] Content { get; init; } = [];

            public string? Token { get; init; }

            public int Status { get; set; }
        }

        /// <summary>
        /// One upload of an output.
        /// </summary>
        private sealed class FakeNodeUpload
        {
            public NodeArtifactUploadRequest Request { get; init; } = new(null as NodeArtifactUploadRequest);

            public SortedDictionary<int, byte[]> Parts { get; } = [];

            public bool IsCommitted { get; set; }
        }

        private enum FakeNodeFault
        {
            /// <summary>The request does not reach the server.</summary>
            Drop,

            /// <summary>The server handles the request and the answer is lost.</summary>
            Lose,

            /// <summary>The server answers a status and changes nothing.</summary>
            Refuse,

            /// <summary>No answer until the request is cancelled.</summary>
            Hang
        }

        /// <summary>
        /// The node job routes in memory with the rules of 04 §4 the facts need, and the faults of a slow or broken network. It is the network too: no request leaves the process.
        /// </summary>
        private sealed class FakeNodeJobServer : HttpMessageHandler
        {
            private readonly List<(string Verb, FakeNodeFault Fault, int Status, TimeSpan? RetryAfter)> faults = [];

            private readonly Lock @lock = new();

            private readonly NodeJobClock nodeJobClock;

            private readonly Queue<FakeNodeJob> queue = new();

            private readonly Dictionary<string, TaskCompletionSource> holds = [];

            private int sessions;

            private int parts_Now;

            private long version;

            public FakeNodeJobServer(NodeJobClock nodeJobClock)
            {
                this.nodeJobClock = nodeJobClock;
            }

            /// <summary>The round trip of the link: half passes before the server has a request, half before the tray has the answer.</summary>
            public TimeSpan Latency { get; set; }

            /// <summary>The most bytes of a body the link carries in a second, each way; 0 is no cap.</summary>
            public int BytesPerSecond { get; set; }

            /// <summary>Called before the server handles a request.</summary>
            public Action<FakeNodeRequest>? Arriving { get; set; }

            public Dictionary<Guid, FakeNodeJob> Jobs { get; } = [];

            /// <summary>What every part waits for on its way, or null.</summary>
            public TaskCompletionSource? PartGate { get; set; }

            /// <summary>The most requests with a part that were under way at once.</summary>
            public int MostParts { get; private set; }

            /// <summary>Whether nothing reaches the server.</summary>
            public bool Offline { get; set; }

            /// <summary>Answers a request in place of the server, such as the page of a captive portal; null lets the server handle it.</summary>
            public Func<FakeNodeRequest, HttpResponseMessage?>? Override { get; set; }

            public List<FakeNodeRequest> Requests { get; } = [];

            public long Version => Interlocked.Read(ref version);

            /// <summary>Adds a job the next claim gets.</summary>
            public FakeNodeJob Offer(Action<FakeNodeJob>? action = null)
            {
                FakeNodeJob result = new();
                action?.Invoke(result);
                lock (@lock)
                {
                    Jobs[result.Id] = result;
                    queue.Enqueue(result);
                }

                return result;
            }

            /// <summary>Faults the next <paramref name="count"/> requests of a route.</summary>
            public void Fault(string verb, FakeNodeFault fakeNodeFault, int count = 1, int status = 0, TimeSpan? retryAfter = null)
            {
                lock (@lock)
                {
                    for (int i = 0; i < count; i++)
                    {
                        faults.Add((verb, fakeNodeFault, status, retryAfter));
                    }
                }
            }

            /// <summary>Holds the answer to the next request of a route until the result is set; the server has handled the request by then.</summary>
            public TaskCompletionSource Hold(string verb)
            {
                TaskCompletionSource result = new(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (@lock)
                {
                    holds[verb] = result;
                }

                return result;
            }

            public List<FakeNodeRequest> Of(string verb)
            {
                lock (@lock)
                {
                    return Requests.FindAll(x => x.Verb == verb);
                }
            }

            public List<string> Verbs()
            {
                lock (@lock)
                {
                    return Requests.ConvertAll(x => x.Verb);
                }
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref version);
                try
                {
                    string route = request.RequestUri!.AbsolutePath.TrimStart('/');
                    byte[] content = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
                    bool isPart = request.Method == HttpMethod.Put;
                    string body = request.Content is null || isPart ? "{}" : Encoding.UTF8.GetString(content);

                    if (route.StartsWith("node/session", StringComparison.Ordinal))
                    {
                        if (Offline)
                        {
                            throw new HttpRequestException("No network.");
                        }

                        return route == "node/session/challenge"
                            ? JsonAnswer(200, new NodeSessionChallengeResult("challenge", 60))
                            : JsonAnswer(200, new NodeSessionResult("digi_node_" + Interlocked.Increment(ref sessions), 900));
                    }

                    string[] parts = route.Split('/');
                    string verb = isPart ? "part" : parts[^1];
                    Guid jobId = parts.Length >= 4 ? Guid.Parse(parts[2]) : Guid.Empty;
                    if (isPart)
                    {
                        lock (@lock)
                        {
                            MostParts = Math.Max(MostParts, ++parts_Now);
                        }
                    }

                    try
                    {
                        if (isPart && PartGate is TaskCompletionSource taskCompletionSource)
                        {
                            await taskCompletionSource.Task.WaitAsync(cancellationToken);
                        }

                        await TransferAsync(content.Length, cancellationToken);
                    }
                    finally
                    {
                        if (isPart)
                        {
                            lock (@lock)
                            {
                                parts_Now--;
                            }
                        }
                    }

                    FakeNodeRequest fakeNodeRequest = new(verb, jobId, (JsonNode.Parse(body) as JsonObject)!, nodeJobClock.GetUtcNow())
                    {
                        UploadId = parts.Length > 6 ? Guid.Parse(parts[5]) : Guid.Empty,
                        Number = isPart ? int.Parse(parts[^1], CultureInfo.InvariantCulture) : 0,
                        Content = isPart ? content : [],
                        Token = request.Headers.Authorization?.Parameter
                    };

                    (string Verb, FakeNodeFault Fault, int Status, TimeSpan? RetryAfter)? fault = null;
                    lock (@lock)
                    {
                        Requests.Add(fakeNodeRequest);
                        int index = faults.FindIndex(x => x.Verb == verb);
                        if (index >= 0)
                        {
                            fault = faults[index];
                            faults.RemoveAt(index);
                        }
                    }

                    Arriving?.Invoke(fakeNodeRequest);

                    if (Offline || fault?.Fault == FakeNodeFault.Drop)
                    {
                        throw new HttpRequestException("The request did not reach the server.");
                    }

                    if (fault?.Fault == FakeNodeFault.Hang)
                    {
                        await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);
                    }

                    if (fault?.Fault == FakeNodeFault.Refuse)
                    {
                        fakeNodeRequest.Status = fault.Value.Status;
                        return JsonAnswer(fault.Value.Status, new NodeErrorResult(null, "No."), fault.Value.RetryAfter);
                    }

                    HttpResponseMessage result;
                    TaskCompletionSource? hold;
                    lock (@lock)
                    {
                        result = Override?.Invoke(fakeNodeRequest) ?? Answer(fakeNodeRequest);
                        holds.Remove(verb, out hold);
                    }

                    if (hold is not null)
                    {
                        await hold.Task.WaitAsync(cancellationToken);
                    }

                    fakeNodeRequest.Status = (int)result.StatusCode;
                    await TransferAsync(result.Content is null ? 0 : (await result.Content.ReadAsByteArrayAsync(cancellationToken)).Length, cancellationToken);

                    if (fault?.Fault == FakeNodeFault.Lose)
                    {
                        result.Dispose();
                        throw new HttpRequestException("The answer was lost.");
                    }

                    return result;
                }
                finally
                {
                    Interlocked.Increment(ref version);
                }
            }

            // The time one leg of the slow link takes, on the clock of the fact.
            private async Task TransferAsync(int bytes, CancellationToken cancellationToken)
            {
                TimeSpan timeSpan = (Latency / 2) + (BytesPerSecond > 0 ? TimeSpan.FromSeconds((double)bytes / BytesPerSecond) : TimeSpan.Zero);
                if (timeSpan > TimeSpan.Zero)
                {
                    await Task.Delay(timeSpan, nodeJobClock, cancellationToken);
                }
            }

            private static HttpResponseMessage Refusal(int status)
            {
                return JsonAnswer(status, new NodeErrorResult(null, "No."));
            }

            private static HttpResponseMessage State(FakeNodeJob fakeNodeJob)
            {
                return JsonAnswer(200, new NodeJobStateResult(fakeNodeJob.Id, fakeNodeJob.Status, fakeNodeJob.Reason));
            }

            private static bool IsTerminal(NodeJobStatus nodeJobStatus)
            {
                return nodeJobStatus is NodeJobStatus.Succeeded or NodeJobStatus.Failed or NodeJobStatus.Canceled or NodeJobStatus.Expired;
            }

            private void Renew(FakeNodeJob fakeNodeJob)
            {
                fakeNodeJob.LeaseExpiresAt = nodeJobClock.GetUtcNow() + TimeSpan.FromSeconds(fakeNodeJob.LeaseSeconds);
                fakeNodeJob.ClaimUsed = true;
            }

            private HttpResponseMessage Upload(FakeNodeRequest fakeNodeRequest, FakeNodeJob fakeNodeJob)
            {
                if (fakeNodeJob.DeliveryToken is null || fakeNodeRequest.Token != fakeNodeJob.DeliveryToken || nodeJobClock.GetUtcNow() >= fakeNodeJob.DeliveryTokenExpiresAt)
                {
                    return Refusal(401);
                }

                if (fakeNodeRequest.Verb == "uploads")
                {
                    Guid uploadId = Guid.NewGuid();
                    fakeNodeJob.Uploads[uploadId] = new FakeNodeUpload() { Request = new NodeArtifactUploadRequest(fakeNodeRequest.Body.DeepClone() as JsonObject) };
                    return JsonAnswer(200, new NodeArtifactUploadResult(uploadId));
                }

                if (!fakeNodeJob.Uploads.TryGetValue(fakeNodeRequest.UploadId, out FakeNodeUpload? fakeNodeUpload))
                {
                    return Refusal(404);
                }

                if (fakeNodeRequest.Verb == "part")
                {
                    if (fakeNodeUpload.IsCommitted)
                    {
                        return JsonAnswer(409, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.Conflict, "No."));
                    }

                    fakeNodeUpload.Parts[fakeNodeRequest.Number] = fakeNodeRequest.Content;
                    return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
                }

                if (fakeNodeUpload.Parts.Count == 0 || fakeNodeUpload.Parts.Keys.Last() != fakeNodeUpload.Parts.Count)
                {
                    return JsonAnswer(409, new NodeErrorResult(DiGi.Node.Constants.NodeErrorCode.Conflict, "A part is missing."));
                }

                fakeNodeUpload.IsCommitted = true;
                return JsonAnswer(200, new NodeArtifactResult(fakeNodeUpload.Request.Sha256, fakeNodeUpload.Request.Kind, null, null, 1, 1));
            }

            private HttpResponseMessage Answer(FakeNodeRequest fakeNodeRequest)
            {
                if (fakeNodeRequest.Verb == "claim")
                {
                    if (!queue.TryDequeue(out FakeNodeJob? fakeNodeJob_Claimed))
                    {
                        return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
                    }

                    fakeNodeJob_Claimed.ClaimId = Guid.NewGuid();
                    fakeNodeJob_Claimed.Status = NodeJobStatus.Claimed;
                    fakeNodeJob_Claimed.Attempts++;
                    Renew(fakeNodeJob_Claimed);
                    fakeNodeJob_Claimed.Apply("claim");

                    return JsonAnswer(200, ClaimResult(fakeNodeJob_Claimed));
                }

                if (!Jobs.TryGetValue(fakeNodeRequest.JobId, out FakeNodeJob? fakeNodeJob))
                {
                    return Refusal(404);
                }

                if (fakeNodeJob.Status is NodeJobStatus.Claimed or NodeJobStatus.Running && nodeJobClock.GetUtcNow() > fakeNodeJob.LeaseExpiresAt)
                {
                    fakeNodeJob.Status = NodeJobStatus.Interrupted;
                    fakeNodeJob.LeaseExpiries++;
                }

                if (fakeNodeRequest.Verb is "uploads" or "part" or "commit")
                {
                    return Upload(fakeNodeRequest, fakeNodeJob);
                }

                Guid claimId = new NodeJobRequest(fakeNodeRequest.Body.DeepClone() as JsonObject).ClaimId;
                bool isCurrent = claimId == fakeNodeJob.ClaimId;

                switch (fakeNodeRequest.Verb)
                {
                    case "deliver":
                        if (!isCurrent || (IsTerminal(fakeNodeJob.Status) && fakeNodeJob.Status != NodeJobStatus.Expired))
                        {
                            return Refusal(409);
                        }

                        fakeNodeJob.DeliveryToken = "digi_job_" + Guid.NewGuid().ToString("N");
                        fakeNodeJob.DeliveryTokenExpiresAt = nodeJobClock.GetUtcNow() + TimeSpan.FromMinutes(15);
                        return JsonAnswer(200, new NodeJobDeliveryResult(fakeNodeJob.DeliveryToken, 900));

                    case "start":
                        if (!isCurrent)
                        {
                            return Refusal(409);
                        }

                        if (fakeNodeJob.Status == NodeJobStatus.Claimed)
                        {
                            fakeNodeJob.Status = NodeJobStatus.Running;
                            fakeNodeJob.Apply("start");
                            Renew(fakeNodeJob);
                            return State(fakeNodeJob);
                        }

                        return fakeNodeJob.Status is NodeJobStatus.Running or NodeJobStatus.CancelRequested ? State(fakeNodeJob) : Refusal(409);

                    case "progress":
                        if (!isCurrent || fakeNodeJob.Status is not (NodeJobStatus.Claimed or NodeJobStatus.Running or NodeJobStatus.CancelRequested))
                        {
                            return Refusal(409);
                        }

                        NodeJobProgressRequest nodeJobProgressRequest = new(fakeNodeRequest.Body.DeepClone() as JsonObject);
                        Renew(fakeNodeJob);
                        fakeNodeJob.LogLines.AddRange(nodeJobProgressRequest.LogLines ?? []);
                        if (nodeJobProgressRequest.CheckpointJson is not null && nodeJobProgressRequest.CheckpointSeq > fakeNodeJob.CheckpointSeq)
                        {
                            fakeNodeJob.CheckpointJson = nodeJobProgressRequest.CheckpointJson;
                            fakeNodeJob.CheckpointSeq = nodeJobProgressRequest.CheckpointSeq;
                        }

                        bool isCancel = fakeNodeJob.Status == NodeJobStatus.CancelRequested;
                        return JsonAnswer(200, new NodeJobProgressResult(isCancel, isCancel ? fakeNodeJob.Reason : NodeJobReason.Undefined, fakeNodeJob.LeaseSeconds, isCancel ? null : fakeNodeJob.NewToken(), null));

                    case "complete":
                        if (fakeNodeJob.Status == NodeJobStatus.Succeeded)
                        {
                            return isCurrent ? State(fakeNodeJob) : Refusal(409);
                        }

                        if (IsTerminal(fakeNodeJob.Status) && fakeNodeJob.Status != NodeJobStatus.Expired)
                        {
                            return Refusal(409);
                        }

                        if (fakeNodeJob.OutputCount != fakeNodeJob.Uploads.Values.Where(x => x.IsCommitted).Select(x => x.Request.OutputName).Distinct().Count())
                        {
                            fakeNodeJob.Status = NodeJobStatus.Failed;
                            fakeNodeJob.Reason = NodeJobReason.OutputMismatch;
                            return State(fakeNodeJob);
                        }

                        fakeNodeJob.Status = NodeJobStatus.Succeeded;
                        fakeNodeJob.ResultJson = new NodeJobCompleteRequest(fakeNodeRequest.Body.DeepClone() as JsonObject).ResultJson;
                        fakeNodeJob.Apply("complete");
                        return State(fakeNodeJob);

                    case "fail":
                        if (isCurrent && fakeNodeJob.Status == NodeJobStatus.Failed)
                        {
                            return State(fakeNodeJob);
                        }

                        if (!isCurrent || IsTerminal(fakeNodeJob.Status))
                        {
                            return Refusal(409);
                        }

                        fakeNodeJob.Status = NodeJobStatus.Failed;
                        fakeNodeJob.Reason = new NodeJobFailRequest(fakeNodeRequest.Body.DeepClone() as JsonObject).Reason;
                        fakeNodeJob.Apply("fail");
                        return State(fakeNodeJob);

                    case "canceled":
                        if (isCurrent && fakeNodeJob.Status == NodeJobStatus.Canceled)
                        {
                            return State(fakeNodeJob);
                        }

                        if (!isCurrent || IsTerminal(fakeNodeJob.Status))
                        {
                            return Refusal(409);
                        }

                        NodeJobReason nodeJobReason = new NodeJobCanceledRequest(fakeNodeRequest.Body.DeepClone() as JsonObject).Reason;
                        fakeNodeJob.Status = nodeJobReason == NodeJobReason.HandedBack ? NodeJobStatus.Queued : NodeJobStatus.Canceled;
                        fakeNodeJob.Reason = nodeJobReason;
                        fakeNodeJob.Apply("canceled");
                        return State(fakeNodeJob);

                    case "abandon":
                        NodeJobAbandonRequest nodeJobAbandonRequest = new(fakeNodeRequest.Body.DeepClone() as JsonObject);
                        if (isCurrent && fakeNodeJob.Status is NodeJobStatus.Interrupted or NodeJobStatus.Queued)
                        {
                            return State(fakeNodeJob);
                        }

                        if (!isCurrent || IsTerminal(fakeNodeJob.Status))
                        {
                            return Refusal(409);
                        }

                        fakeNodeJob.Status = nodeJobAbandonRequest.Reason == NodeJobReason.HandedBack ? NodeJobStatus.Queued
                            : !nodeJobAbandonRequest.WorkerAlive && !fakeNodeJob.Idempotent ? NodeJobStatus.Expired : NodeJobStatus.Interrupted;
                        fakeNodeJob.Reason = nodeJobAbandonRequest.Reason;
                        fakeNodeJob.Apply("abandon");
                        return State(fakeNodeJob);

                    case "resume":
                        NodeJobResumeRequest nodeJobResumeRequest = new(fakeNodeRequest.Body.DeepClone() as JsonObject);
                        if (!nodeJobResumeRequest.WorkerAlive && claimId == fakeNodeJob.PreviousClaimId && !fakeNodeJob.ClaimUsed)
                        {
                            return ResumeAnswer(fakeNodeJob);
                        }

                        if (!isCurrent || IsTerminal(fakeNodeJob.Status) || fakeNodeJob.Status is NodeJobStatus.Queued or NodeJobStatus.CancelRequested)
                        {
                            return Refusal(409);
                        }

                        if (!nodeJobResumeRequest.WorkerAlive)
                        {
                            if (!fakeNodeJob.Idempotent || fakeNodeJob.Attempts >= fakeNodeJob.MaxAttempts)
                            {
                                fakeNodeJob.Status = NodeJobStatus.Expired;
                                return Refusal(409);
                            }

                            fakeNodeJob.PreviousClaimId = fakeNodeJob.ClaimId;
                            fakeNodeJob.ClaimId = Guid.NewGuid();
                            fakeNodeJob.Attempts++;
                            fakeNodeJob.Apply("resume");
                        }
                        else if (fakeNodeJob.Status == NodeJobStatus.Interrupted)
                        {
                            fakeNodeJob.Apply("resume");
                        }

                        // A new claim after a restart starts again; a live worker goes on.
                        fakeNodeJob.Status = nodeJobResumeRequest.WorkerAlive ? NodeJobStatus.Running : NodeJobStatus.Claimed;
                        Renew(fakeNodeJob);
                        fakeNodeJob.ClaimUsed = nodeJobResumeRequest.WorkerAlive;
                        return ResumeAnswer(fakeNodeJob);

                    default:
                        return Refusal(404);
                }
            }

            private static NodeJobClaimResult ClaimResult(FakeNodeJob fakeNodeJob)
            {
                return new NodeJobClaimResult(
                    fakeNodeJob.Id,
                    fakeNodeJob.ClaimId,
                    fakeNodeJob.LeaseSeconds,
                    600,
                    fakeNodeJob.ResumeLimitSeconds,
                    null,
                    fakeNodeJob.CheckpointJson,
                    fakeNodeJob.CheckpointSeq,
                    fakeNodeJob.Attempts,
                    new NodePackageReference("aa", "bb", PackageTrust.System, new PackageEntryPoint("Facts.dll", "Facts.Packages.SolveTask")),
                    "{}",
                    null,
                    fakeNodeJob.NewToken(),
                    null,
                    new PackageExecution(fakeNodeJob.Idempotent, false, fakeNodeJob.MaxAttempts, true),
                    null,
                    new NodeJobReservation(fakeNodeJob.Threads, fakeNodeJob.MemoryMiB, 1, 1));
            }

            private static HttpResponseMessage ResumeAnswer(FakeNodeJob fakeNodeJob)
            {
                return JsonAnswer(200, new NodeJobResumeResult(fakeNodeJob.ClaimId, fakeNodeJob.LeaseSeconds, fakeNodeJob.NewToken(), null, fakeNodeJob.CheckpointJson, fakeNodeJob.CheckpointSeq, fakeNodeJob.Attempts));
            }
        }

        /// <summary>
        /// A worker a fact drives. By default it ignores <see cref="Cancel"/>, as a script that does not look at its token, and ends when killed.
        /// </summary>
        private sealed class FakeNodeWorker : INodeWorker
        {
            private readonly NodeJobClock? nodeJobClock;

            private readonly TaskCompletionSource<NodeWorkerOutcome> taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public FakeNodeWorker(NodeJobClaimResult nodeJobClaimResult, string? checkpointJson, NodeJobClock? nodeJobClock)
            {
                NodeJobClaimResult = nodeJobClaimResult;
                CheckpointJson = checkpointJson;
                this.nodeJobClock = nodeJobClock;
            }

            public event EventHandler<NodeWorkerReport>? Reported;

            public bool AllowOnBattery { get; set; } = true;

            public NodeSandboxMode NodeSandboxMode { get; set; }

            public int Cancels { get; private set; }

            public string? CheckpointJson { get; }

            public Task<NodeWorkerOutcome> Completion => taskCompletionSource.Task;

            /// <summary>Whether the worker stops by itself when asked to.</summary>
            public bool CompletesOnCancel { get; set; }

            /// <summary>Whether a killed worker says it ended.</summary>
            public bool CompletesOnKill { get; set; } = true;

            public bool IsCollecting { get; set; }

            public bool IsDisposed { get; private set; }

            public bool IsKilled => KilledAt is not null;

            public Guid JobId => NodeJobClaimResult.JobId;

            public DateTimeOffset? KilledAt { get; private set; }

            public NodeJobClaimResult NodeJobClaimResult { get; }

            public bool UsesGpu { get; set; }

            public void Cancel()
            {
                Cancels++;
                if (CompletesOnCancel)
                {
                    taskCompletionSource.TrySetResult(new NodeWorkerOutcome(NodeOutboxKind.Canceled, NodeJobReason.Undefined, null, null, null, null));
                }
            }

            public void Complete(string? resultJson = "{\"done\":1}", IEnumerable<NodeOutboxOutput>? nodeOutboxOutputs = null)
            {
                taskCompletionSource.TrySetResult(new NodeWorkerOutcome(NodeOutboxKind.Complete, NodeJobReason.Undefined, resultJson, null, null, null, nodeOutboxOutputs));
            }

            public void Dispose()
            {
                IsDisposed = true;
            }

            public void Kill()
            {
                KilledAt ??= nodeJobClock?.GetUtcNow() ?? DateTimeOffset.UtcNow;
                if (CompletesOnKill)
                {
                    taskCompletionSource.TrySetResult(new NodeWorkerOutcome(NodeOutboxKind.Fail, NodeJobReason.Crash, null, "Killed", "Killed.", null));
                }
            }

            public void Report(long? current, long? total, string? message = null, List<string>? logLines = null, string? checkpointJson = null)
            {
                Reported?.Invoke(this, new NodeWorkerReport(current, total, message, logLines, checkpointJson));
            }
        }

        /// <summary>
        /// A host of workers that starts <see cref="FakeNodeWorker"/>s.
        /// </summary>
        private sealed class FakeNodeWorkerHost : INodeWorkerHost
        {
            private readonly NodeJobClock? nodeJobClock;

            private long version;

            public FakeNodeWorkerHost(NodeJobClock? nodeJobClock = null)
            {
                this.nodeJobClock = nodeJobClock;
            }

            public Action<FakeNodeWorker>? Configure { get; set; }

            /// <summary>What the preparation does with the folder of the job, without looking at its token.</summary>
            public Func<string, Task>? Preparing { get; set; }

            /// <summary>Holds the preparation until the fact releases it.</summary>
            public TaskCompletionSource? PrepareGate { get; set; }

            /// <summary>The token of every job that was prepared.</summary>
            public ConcurrentDictionary<Guid, NodeJobToken> Tokens { get; } = [];

            public NodeWorkerOutcome? PrepareOutcome { get; set; }

            public int? RuntimeApi => 1;

            public bool? SandboxOk { get; set; } = true;

            public bool StartsNothing { get; set; }

            public long Version => Interlocked.Read(ref version);

            public List<FakeNodeWorker> Workers { get; } = [];

            public string? WorkerVersion => "0.1.0";

            /// <summary>The processor shares the host was given, in order.</summary>
            public List<int> CpuPercents { get; } = [];

            /// <summary>The number of workers that existed at each call of <see cref="DeleteLeftoverProfiles"/>.</summary>
            public List<int> LeftoverDeletes { get; } = [];

            /// <summary>Whether <see cref="DeleteLeftoverProfiles"/> throws, as when Windows refuses.</summary>
            public bool LeftoverDeleteFails { get; set; }

            public int? SpeedSingle { get; set; }

            /// <summary>How often the package cache was tidied.</summary>
            public int Sweeps { get; private set; }

            public void Sweep()
            {
                Sweeps++;
            }

            /// <summary>The threads of each measurement, in order.</summary>
            public List<int> Measurements { get; } = [];

            /// <summary>How a measurement ends, or null when it runs until it is cancelled.</summary>
            public Func<BenchmarkSpecification?>? Measure { get; set; }

            public async Task<BenchmarkSpecification?> MeasureAsync(int threads, CancellationToken cancellationToken = default)
            {
                Measurements.Add(threads);
                Interlocked.Increment(ref version);
                if (Measure is null)
                {
                    await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    return null;
                }

                return Measure();
            }

            /// <summary>How often the sandbox was checked.</summary>
            public int SandboxChecks { get; private set; }

            /// <summary>What the check does, or null when it changes nothing.</summary>
            public Func<Task>? SandboxCheck { get; set; }

            public async Task CheckSandboxAsync(CancellationToken cancellationToken = default)
            {
                SandboxChecks++;
                Interlocked.Increment(ref version);
                if (SandboxCheck is not null)
                {
                    await SandboxCheck();
                }
            }

            public void DeleteLeftoverProfiles()
            {
                lock (Workers)
                {
                    LeftoverDeletes.Add(Workers.Count);
                }

                if (LeftoverDeleteFails)
                {
                    throw new InvalidOperationException("Windows did not delete the profile.");
                }
            }

            public async Task<NodeWorkerOutcome?> PrepareAsync(NodeJobClaimResult nodeJobClaimResult, string jobDirectory, NodeJobToken nodeJobToken, CancellationToken cancellationToken = default)
            {
                Tokens[nodeJobClaimResult.JobId] = nodeJobToken;
                Interlocked.Increment(ref version);
                if (Preparing is not null)
                {
                    await Preparing(jobDirectory);
                }

                if (PrepareGate is not null)
                {
                    await PrepareGate.Task.WaitAsync(cancellationToken);
                }

                return PrepareOutcome;
            }

            public void SetCpuPercent(int cpuPercent)
            {
                CpuPercents.Add(cpuPercent);
            }

            public Task<INodeWorker?> StartAsync(NodeJobClaimResult nodeJobClaimResult, string jobDirectory, string? checkpointJson, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref version);
                if (StartsNothing)
                {
                    return Task.FromResult<INodeWorker?>(null);
                }

                FakeNodeWorker result = new(nodeJobClaimResult, checkpointJson, nodeJobClock);
                Configure?.Invoke(result);
                lock (Workers)
                {
                    Workers.Add(result);
                }

                return Task.FromResult<INodeWorker?>(result);
            }

            public FakeNodeWorker? Worker(Guid jobId)
            {
                lock (Workers)
                {
                    return Workers.FindLast(x => x.JobId == jobId);
                }
            }
        }

        /// <summary>
        /// The turn of the Windows profiles as a fact sets it.
        /// </summary>
        private sealed class FakeNodeRunTurn : INodeRunTurn
        {
            /// <summary>Whether no other profile holds the turn.</summary>
            public bool CanTake { get; set; } = true;

            public bool IsHeld { get; private set; }

            public bool IsRequested { get; set; }

            public int Releases { get; private set; }

            public void Dispose()
            {
            }

            public void Release()
            {
                if (IsHeld)
                {
                    Releases++;
                }

                IsHeld = false;
            }

            public bool TryTake()
            {
                IsHeld = CanTake;
                return IsHeld;
            }
        }

        /// <summary>
        /// The jobs of a tray with a fake computer, clock, host of workers, turn and server, in a data folder of its own. <see cref="AdvanceAsync"/> passes the time a second at a time and takes a look at the jobs after each, as <see cref="NodeJobManager.RunAsync"/> does.
        /// </summary>
        private sealed class NodeJobHarness : IAsyncDisposable
        {
            private readonly List<NodeJobManager> nodeJobManagers = [];

            private readonly List<NodeSession> nodeSessions = [];

            private readonly MemoryNodeKeyStore memoryNodeKeyStore = new();

            private Task? task_Tick;

            public NodeJobHarness(bool withHost = true)
            {
                Server = new FakeNodeJobServer(Clock);
                Host = new FakeNodeWorkerHost(Clock);
                memoryNodeKeyStore.Create("stub.key");
                Assert.True(new NodeIdentity(Guid.NewGuid(), "stub.key", NodeKeyKind.Software, null, Clock.GetUtcNow()).Write(IdentityPath));
                Manager = CreateManager(withHost);
            }

            public NodeBudget Budget { get; set; } = new(16, 16384, 50, 0);

            public NodeJobClock Clock { get; } = new();

            public string DirectoryPath { get; } = NewNodeDirectory();

            public FakeNodeWorkerHost Host { get; }

            public MemoryNodeKeyStore KeyStore => memoryNodeKeyStore;

            public string IdentityPath => Path.Combine(DirectoryPath, "identity.json");

            public string JournalPath => Path.Combine(DirectoryPath, FileName.Journal);

            public FakeNodeMachine Machine { get; } = new();

            public NodeJobManager Manager { get; private set; }

            public List<string> ResumedTexts { get; } = [];

            public FakeNodeRunTurn RunTurn { get; } = new();

            /// <summary>The session of the newest manager.</summary>
            public NodeSession Session => nodeSessions[^1];

            public FakeNodeJobServer Server { get; }

            public NodeSettingOptions Settings { get; set; } = new();

            /// <summary>A second start of the tray on the same data folder.</summary>
            public NodeJobManager Restart(bool withHost = true)
            {
                task_Tick = null;
                Manager = CreateManager(withHost);
                return Manager;
            }

            public string OutboxPath(Guid jobId)
            {
                return Path.Combine(DirectoryPath, DirectoryName.Outbox, jobId.ToString("D") + ".json");
            }

            public string RejectedPath(Guid jobId)
            {
                return Path.Combine(DirectoryPath, DirectoryName.Outbox, DirectoryName.Rejected, jobId.ToString("D") + ".json");
            }

            /// <summary>Passes on what a heartbeat would say about waiting jobs.</summary>
            public void Offer(bool jobAvailable = true, params NodeJobCancellation[] nodeJobCancellations)
            {
                Manager.Accept(new NodeHeartbeatResult(jobAvailable, nodeJobCancellations, null, null, null, null, null, null, 15, 10, "Studio", 0, 0, 0, 120, 600, 86400, false, false, null), Budget);
            }

            /// <summary>Claims the offered jobs and waits until a worker of each runs.</summary>
            public async Task<List<FakeNodeWorker>> RunJobsAsync(params FakeNodeJob[] fakeNodeJobs)
            {
                Offer();
                await TickAsync();
                await UntilAsync(() => fakeNodeJobs.All(x => Host.Worker(x.Id) is not null && x.Status == NodeJobStatus.Running), "The workers did not start.");

                return [.. fakeNodeJobs.Select(x => Host.Worker(x.Id)!)];
            }

            public async Task<(FakeNodeJob FakeNodeJob, FakeNodeWorker FakeNodeWorker)> RunJobAsync(Action<FakeNodeJob>? action = null)
            {
                FakeNodeJob fakeNodeJob = Server.Offer(action);
                List<FakeNodeWorker> fakeNodeWorkers = await RunJobsAsync(fakeNodeJob);

                return (fakeNodeJob, fakeNodeWorkers[0]);
            }

            /// <summary>Takes a look and waits for it, unless one that hangs on the server is still running.</summary>
            public async Task TickAsync()
            {
                if (task_Tick is { IsCompleted: false })
                {
                    await SettleAsync();
                    return;
                }

                if (task_Tick is not null)
                {
                    await task_Tick;
                }

                task_Tick = Task.Run(() => Manager.TickAsync());
                await SettleAsync();
            }

            public async Task AdvanceAsync(int seconds, bool tick = true)
            {
                for (int i = 0; i < seconds; i++)
                {
                    Clock.Advance(TimeSpan.FromSeconds(1));
                    await SettleAsync();
                    if (tick)
                    {
                        await TickAsync();
                    }
                }
            }

            /// <summary>Passes the time until a condition holds, at most this many seconds of the fake clock.</summary>
            public async Task UntilAsync(Func<bool> func, string message = "The expected state was not reached.", int seconds = 60, bool tick = true)
            {
                await SettleAsync();
                for (int i = 0; i < seconds && !func(); i++)
                {
                    await AdvanceAsync(1, tick);
                }

                Assert.True(func(), message);
            }

            /// <summary>Waits, in real time, until the tray did nothing for a moment.</summary>
            public async Task SettleAsync()
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                while (stopwatch.Elapsed < TimeSpan.FromSeconds(2))
                {
                    long version = Clock.Version + Server.Version + Host.Version;
                    await Task.Delay(10);
                    if (version == Clock.Version + Server.Version + Host.Version && task_Tick is not { IsCompleted: false })
                    {
                        return;
                    }

                    // A look that waits for the clock, such as on a request that hangs, is not waited for.
                    if (stopwatch.Elapsed > TimeSpan.FromMilliseconds(200) && version == Clock.Version + Server.Version + Host.Version)
                    {
                        return;
                    }
                }
            }

            public async ValueTask DisposeAsync()
            {
                foreach (NodeJobManager nodeJobManager in nodeJobManagers)
                {
                    nodeJobManager.Dispose();
                }

                Stopwatch stopwatch = Stopwatch.StartNew();
                while (nodeJobManagers.Any(x => x.IsRunning) && stopwatch.Elapsed < TimeSpan.FromSeconds(3))
                {
                    await Task.Delay(10);
                }

                nodeSessions.ForEach(x => x.Dispose());

                try
                {
                    Directory.Delete(DirectoryPath, true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A file of a job that still ends; the temporary folder is left behind.
                }
            }

            private NodeJobManager CreateManager(bool withHost)
            {
                NodeWebAPIClient nodeWebAPIClient = ClientOf(Server);
                NodeSession nodeSession = new(memoryNodeKeyStore, nodeWebAPIClient, IdentityPath, Clock);
                nodeSessions.Add(nodeSession);

                NodeJobManager result = new(withHost ? Host : null, RunTurn, Machine, nodeSession, nodeWebAPIClient, DirectoryPath, () => Settings, Clock);
                result.Resumed += (sender, text) => ResumedTexts.Add(text);
                nodeJobManagers.Add(result);

                return result;
            }
        }

        /// <summary>Writes what a tray that was switched off leaves behind for a running job.</summary>
        private static FakeNodeJob SeedInterruptedJob(NodeJobHarness nodeJobHarness, string? checkpointJson = null, bool idempotent = true)
        {
            FakeNodeJob result = nodeJobHarness.Server.Offer(x =>
            {
                x.Idempotent = idempotent;
                x.CheckpointJson = checkpointJson;
                x.CheckpointSeq = checkpointJson is null ? 0 : 3;
            });

            // The claim is made on the server without a tray.
            using HttpClient httpClient = new(nodeJobHarness.Server, false) { BaseAddress = new Uri("http://localhost/") };
            using HttpResponseMessage httpResponseMessage = httpClient.PostAsync("node/jobs/claim", new StringContent("{}")).GetAwaiter().GetResult();
            NodeJobClaimResult nodeJobClaimResult = new(JsonNode.Parse(httpResponseMessage.Content.ReadAsStringAsync().GetAwaiter().GetResult()) as JsonObject);
            result.Status = NodeJobStatus.Running;
            nodeJobHarness.Server.Requests.Clear();

            NodeJobStore nodeJobStore = new(nodeJobHarness.DirectoryPath);
            Assert.True(nodeJobStore.Write(new NodeJournalEntry(result.Id, result.ClaimId, "aa", nodeJobStore.JobDirectory(result.Id), nodeJobHarness.Clock.GetUtcNow(), 120, 86400), nodeJobClaimResult));

            return result;
        }
    }
}