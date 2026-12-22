using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Interfaces;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // The longest a step of the loop may take before a fact fails instead of hanging.
        private static readonly TimeSpan HeartbeatStepTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// A computer whose answers a fact sets.
        /// </summary>
        private sealed class FakeNodeMachine : INodeMachine
        {
            public int? Available { get; set; } = 30000;

            public int? Cpu { get; set; } = 12;

            public TimeSpan? Idle { get; set; } = TimeSpan.FromHours(1);

            public bool? OnBattery { get; set; } = false;

            public int? Battery { get; set; } = 80;

            public int? Build { get; set; } = 26100;

            public int LogicalProcessors { get; set; } = 32;

            public int FreeDiskGiB { get; set; } = 200;

            public int SpecificationCalls { get; private set; }

            /// <summary>The number of the next calls of <see cref="AvailableMemoryMiB"/> that throw.</summary>
            public int Failures { get; set; }

            public int? BatteryPercent()
            {
                return Battery;
            }

            public int? AvailableMemoryMiB()
            {
                if (Failures > 0)
                {
                    Failures--;
                    throw new InvalidOperationException("Windows did not say.");
                }

                return Available;
            }

            public int? CpuPercent()
            {
                return Cpu;
            }

            public TimeSpan? IdleTime()
            {
                return Idle;
            }

            public bool? IsOnBattery()
            {
                return OnBattery;
            }

            public int? OsBuild()
            {
                return Build;
            }

            public DateTimeOffset? OsUpdatedAt()
            {
                return new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
            }

            public NodeSpecification? Specification()
            {
                SpecificationCalls++;

                return new NodeSpecification(
                    new CpuSpecification("Fact processor", LogicalProcessors / 2, LogicalProcessors, 4500),
                    65536,
                    [new GpuSpecification("Fact adapter", "NVIDIA", 32768, true), new GpuSpecification("Small adapter", "Intel", null, null)],
                    FreeDiskGiB,
                    "Windows 11 Pro 24H2 (26100)",
                    Build,
                    OsUpdatedAt(),
                    "10.0.1",
                    false,
                    null);
            }
        }

        /// <summary>
        /// One heartbeat that reached the stub server and waits for its answer.
        /// </summary>
        private sealed class HeartbeatCall
        {
            public required NodeHeartbeatRequest Request { get; init; }

            public required string? Token { get; init; }

            public required int Wait { get; init; }

            public required CancellationToken CancellationToken { get; init; }

            public TaskCompletionSource<HttpResponseMessage> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>Completes when the request is over, answered or cancelled.</summary>
            public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void Answer(NodeHeartbeatResult nodeHeartbeatResult)
            {
                Response.TrySetResult(JsonAnswer(200, nodeHeartbeatResult));
            }

            public void Refuse(int statusCode, TimeSpan? retryAfter = null)
            {
                Response.TrySetResult(JsonAnswer(statusCode, new NodeErrorResult(null, "No."), retryAfter));
            }
        }

        /// <summary>
        /// One wait of the loop, ended by the fact or cancelled by the loop.
        /// </summary>
        private sealed class DelayCall
        {
            public required TimeSpan Delay { get; init; }

            public required CancellationToken CancellationToken { get; init; }

            public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>
        /// A running heartbeat loop with a fake computer, a clock and waits the fact moves, and a stub server whose heartbeats the fact answers one by one.
        /// </summary>
        private sealed class HeartbeatHarness : IAsyncDisposable
        {
            private readonly CancellationTokenSource cancellationTokenSource = new();

            private readonly Channel<DelayCall> channel_Delays = Channel.CreateUnbounded<DelayCall>();

            private readonly Channel<HeartbeatCall> channel_Heartbeats = Channel.CreateUnbounded<HeartbeatCall>();

            private readonly string directoryPath = NewNodeDirectory();

            private int inFlight;

            private Task? task;

            public HeartbeatHarness()
            {
                string identityPath = Path.Combine(directoryPath, "identity.json");

                MemoryNodeKeyStore memoryNodeKeyStore = new();
                memoryNodeKeyStore.Create("stub.key");
                Assert.True(new NodeIdentity(Guid.NewGuid(), "stub.key", NodeKeyKind.Software, null, Clock.UtcNow).Write(identityPath));

                NodeWebAPIClient nodeWebAPIClient = ClientOf(new StubNodeHandler(AnswerAsync));
                NodeSession = new(memoryNodeKeyStore, nodeWebAPIClient, identityPath, Clock);
                Loop = new(Machine, NodeSession, nodeWebAPIClient, () => Settings, Clock, DelayAsync);
                Loop.HeartbeatChanged += (sender, eventArgs) => Changes++;
            }

            public int Changes { get; private set; }

            public NodeTestClock Clock { get; } = new();

            public NodeHeartbeatLoop Loop { get; }

            public FakeNodeMachine Machine { get; } = new();

            /// <summary>The highest number of heartbeats the server had at once.</summary>
            public int MaxInFlight { get; private set; }

            public NodeSession NodeSession { get; }

            /// <summary>The number of sessions the server opened.</summary>
            public int Sessions { get; private set; }

            /// <summary>The status the session routes answer with.</summary>
            public int SessionStatus { get; set; } = 200;

            /// <summary>The number of requests of the session routes.</summary>
            public int SessionRequests { get; private set; }

            public NodeSettingOptions Settings { get; set; } = new();

            public Task Task => task!;

            public void Cancel()
            {
                cancellationTokenSource.Cancel();
            }

            public async ValueTask DisposeAsync()
            {
                cancellationTokenSource.Cancel();
                if (task is not null)
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(HeartbeatStepTimeout));
                }

                NodeSession.Dispose();
                cancellationTokenSource.Dispose();
                Directory.Delete(directoryPath, true);
            }

            /// <summary>The next heartbeat that reaches the server.</summary>
            public async Task<HeartbeatCall> HeartbeatAsync()
            {
                return await channel_Heartbeats.Reader.ReadAsync().AsTask().WaitAsync(HeartbeatStepTimeout);
            }

            /// <summary>Whether a heartbeat reached the server and was not taken yet.</summary>
            public bool HasHeartbeat()
            {
                return channel_Heartbeats.Reader.TryPeek(out _);
            }

            /// <summary>The next wait between two heartbeats; the looks at the activity are passed over.</summary>
            public async Task<DelayCall> PauseAsync()
            {
                while (true)
                {
                    DelayCall result = await channel_Delays.Reader.ReadAsync().AsTask().WaitAsync(HeartbeatStepTimeout);
                    if (result.Delay != Timing.ActivityWatch)
                    {
                        return result;
                    }
                }
            }

            /// <summary>The next look at the activity of the request that is held now.</summary>
            public async Task<DelayCall> WatchAsync()
            {
                while (true)
                {
                    DelayCall result = await channel_Delays.Reader.ReadAsync().AsTask().WaitAsync(HeartbeatStepTimeout);
                    if (result.Delay == Timing.ActivityWatch && !result.CancellationToken.IsCancellationRequested)
                    {
                        return result;
                    }
                }
            }

            /// <summary>Lets the time of a wait pass and ends it.</summary>
            public void End(DelayCall delayCall)
            {
                Clock.UtcNow += delayCall.Delay;
                delayCall.Completion.TrySetResult();
            }

            /// <summary>Answers after the server held the request for the whole time asked.</summary>
            public void AnswerHeld(HeartbeatCall heartbeatCall, NodeHeartbeatResult nodeHeartbeatResult)
            {
                Clock.UtcNow += TimeSpan.FromSeconds(heartbeatCall.Wait);
                heartbeatCall.Answer(nodeHeartbeatResult);
            }

            public void Start()
            {
                task = System.Threading.Tasks.Task.Run(() => Loop.RunAsync(cancellationTokenSource.Token));
            }

            private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage httpRequestMessage, string route, CancellationToken cancellationToken)
            {
                if (route != "node/heartbeat")
                {
                    SessionRequests++;
                    if (SessionStatus != 200)
                    {
                        return JsonAnswer(SessionStatus, new NodeErrorResult(null, "No."));
                    }

                    return route == "node/session/challenge"
                        ? JsonAnswer(200, new NodeSessionChallengeResult("challenge", 60))
                        : JsonAnswer(200, new NodeSessionResult("digi_node_" + ++Sessions, 900));
                }

                JsonObject? jsonObject = JsonNode.Parse(await httpRequestMessage.Content!.ReadAsStringAsync(cancellationToken)) as JsonObject;
                HeartbeatCall heartbeatCall = new()
                {
                    Request = new NodeHeartbeatRequest(jsonObject),
                    Token = httpRequestMessage.Headers.Authorization?.Parameter,
                    Wait = int.Parse(httpRequestMessage.RequestUri!.Query.Replace("?wait=", string.Empty, StringComparison.Ordinal), CultureInfo.InvariantCulture),
                    CancellationToken = cancellationToken
                };

                MaxInFlight = Math.Max(MaxInFlight, Interlocked.Increment(ref inFlight));
                try
                {
                    channel_Heartbeats.Writer.TryWrite(heartbeatCall);
                    return await heartbeatCall.Response.Task.WaitAsync(cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref inFlight);
                    heartbeatCall.Finished.TrySetResult();
                }
            }

            private Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
            {
                DelayCall delayCall = new() { Delay = delay, CancellationToken = cancellationToken };
                cancellationToken.Register(() => delayCall.Completion.TrySetCanceled(cancellationToken));
                channel_Delays.Writer.TryWrite(delayCall);

                return delayCall.Completion.Task;
            }
        }

        private static NodeHeartbeatResult HeartbeatResult(
            int maxWaitSeconds = 10,
            int nextHeartbeatSeconds = 15,
            bool jobAvailable = false,
            bool specificationRequested = false,
            string? code = null,
            string? minimumVersion = null,
            int? minimumWindowsBuild = null,
            string? problemReportAddress = null)
        {
            return new NodeHeartbeatResult(
                jobAvailable,
                null,
                minimumVersion,
                null,
                minimumWindowsBuild,
                null,
                null,
                problemReportAddress,
                nextHeartbeatSeconds,
                maxWaitSeconds,
                "Studio",
                0,
                0,
                0,
                120,
                600,
                86400,
                specificationRequested,
                false,
                code);
        }
    }
}