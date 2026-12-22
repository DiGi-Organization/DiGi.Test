using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // Time enough for a loop that wrongly reacted to a signal to show it.
        private static readonly TimeSpan SignalReaction = TimeSpan.FromMilliseconds(100);

        /// <summary>
        /// Verifies what a heartbeat of a machine without a worker says: no sandbox result, no worker version, no runtime API and no held job, with the settings, the budget, the live load and the specification hash.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_RequestContent()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Settings = new NodeSettingOptions() { DisplayName = "Studio", MaxCpuPercent = 50, MaxMemoryPercent = 40, OwnerJobsFirst = false, RunOnBattery = true, AcceptSharedJobs = true, MaxConcurrentJobs = 2 };
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            NodeHeartbeatRequest nodeHeartbeatRequest = heartbeatCall.Request;

            Assert.Equal("digi_node_1", heartbeatCall.Token);
            Assert.Equal("0.1.0", nodeHeartbeatRequest.AppVersion);
            Assert.Null(nodeHeartbeatRequest.SandboxOk);
            Assert.Null(nodeHeartbeatRequest.WorkerVersion);
            Assert.Null(nodeHeartbeatRequest.RuntimeApi);
            Assert.Empty(nodeHeartbeatRequest.NodeHeldJobs ?? []);
            Assert.Null(nodeHeartbeatRequest.DownKbps);
            Assert.Null(nodeHeartbeatRequest.RttMs);
            Assert.True(string.Equals(System.Environment.MachineName, nodeHeartbeatRequest.MachineName, StringComparison.Ordinal), "The machine name is not the Windows one.");
            Assert.Equal("Studio", nodeHeartbeatRequest.DisplayName);
            Assert.Equal(NodeState.Idle, nodeHeartbeatRequest.State);
            Assert.Equal(NodeBusyReason.Undefined, nodeHeartbeatRequest.BusyReason);
            Assert.Equal(12, nodeHeartbeatRequest.CpuPercent);
            Assert.Equal(30000, nodeHeartbeatRequest.AvailableMemoryMiB);
            Assert.False(nodeHeartbeatRequest.OnBattery);

            Assert.Equal(16, nodeHeartbeatRequest.Budget!.Threads);
            Assert.Equal(26214, nodeHeartbeatRequest.Budget.MemoryMiB);
            Assert.Equal(50, nodeHeartbeatRequest.Budget.DiskGiB);
            Assert.Equal(2, nodeHeartbeatRequest.Budget.MaxConcurrentJobs);

            Assert.Equal(50, nodeHeartbeatRequest.Settings!.MaxCpuPercent);
            Assert.Equal(40, nodeHeartbeatRequest.Settings.MaxMemoryPercent);
            Assert.True(nodeHeartbeatRequest.Settings.RunOnBattery);
            Assert.True(nodeHeartbeatRequest.Settings.AcceptSharedJobs);
            Assert.False(nodeHeartbeatRequest.Settings.OwnerJobsFirst);

            Assert.Equal(DiGi.Node.Query.SpecificationHash(heartbeatHarness.Machine.Specification()), nodeHeartbeatRequest.SpecificationHash);
            Assert.Equal(nodeHeartbeatRequest.SpecificationHash, DiGi.Node.Query.SpecificationHash(nodeHeartbeatRequest.Specification));
        }

        /// <summary>
        /// Verifies the rhythm of 04 §3: wait=10 at once after a held answer while there is room, the hold the server allows up to 60 s, 5 s plain when the budget is full, and 15 s plain when the server holds nothing.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_LongPollBudgetFullAndServerWithoutHold()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(Timing.FirstMaxWaitSeconds, heartbeatCall.Wait);
            Assert.Null(heartbeatHarness.Loop.IsDelivered);
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(10, heartbeatCall.Wait);
            Assert.True(heartbeatHarness.Loop.IsDelivered);
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult(maxWaitSeconds: 90));

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(60, heartbeatCall.Wait);

            // One processor and three quarters of it: no whole thread is left for a job.
            heartbeatHarness.Machine.LogicalProcessors = 1;
            heartbeatHarness.Loop.Signal(true);
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(0, heartbeatCall.Wait);
            Assert.Equal(NodeState.Busy, heartbeatCall.Request.State);
            Assert.Equal(NodeBusyReason.BudgetFull, heartbeatCall.Request.BusyReason);
            Assert.Equal(0, heartbeatCall.Request.Budget!.Threads);
            heartbeatCall.Answer(HeartbeatResult());

            DelayCall delayCall = await heartbeatHarness.PauseAsync();
            Assert.Equal(TimeSpan.FromSeconds(5), delayCall.Delay);
            Assert.False(heartbeatHarness.HasHeartbeat());

            heartbeatHarness.Machine.LogicalProcessors = 32;
            heartbeatHarness.Loop.Signal(true);
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(10, heartbeatCall.Wait);
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult(maxWaitSeconds: 0));

            // Long poll switched off: a plain heartbeat every 15 s.
            for (int i = 0; i < 2; i++)
            {
                delayCall = await heartbeatHarness.PauseAsync();
                Assert.Equal(TimeSpan.FromSeconds(15), delayCall.Delay);
                Assert.False(heartbeatHarness.HasHeartbeat());
                heartbeatHarness.End(delayCall);

                heartbeatCall = await heartbeatHarness.HeartbeatAsync();
                Assert.Equal(0, heartbeatCall.Wait);
                heartbeatCall.Answer(HeartbeatResult(maxWaitSeconds: 0));
            }

            Assert.Equal(1, heartbeatHarness.MaxInFlight);
            Assert.Equal(1, heartbeatHarness.Sessions);
        }

        /// <summary>
        /// Verifies that a signal cancels a held request and sends a fresh one without a pause, many times in a row with never two in flight.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_SignalCancelsTheHeldRequest()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            for (int i = 0; i < 20; i++)
            {
                heartbeatHarness.Loop.Signal();
                heartbeatHarness.Loop.Signal();

                await heartbeatCall.Finished.Task.WaitAsync(HeartbeatStepTimeout);
                Assert.True(heartbeatCall.CancellationToken.IsCancellationRequested);

                heartbeatCall = await heartbeatHarness.HeartbeatAsync();
                Assert.Equal(10, heartbeatCall.Wait);
            }

            // A cancelled request says nothing about the connection.
            Assert.Null(heartbeatHarness.Loop.IsDelivered);
            Assert.Equal(1, heartbeatHarness.MaxInFlight);
        }

        /// <summary>
        /// Verifies that a change of the state or of the busy reason cancels a held request, although nothing signalled it.
        /// </summary>
        [Theory]
        [InlineData("Paused", NodeState.Paused, NodeBusyReason.Undefined)]
        [InlineData("OnBattery", NodeState.Busy, NodeBusyReason.OnBattery)]
        [InlineData("UserActive", NodeState.Busy, NodeBusyReason.UserActive)]
        [InlineData("LowMemory", NodeState.Busy, NodeBusyReason.LowMemory)]
        public async Task NodeHeartbeatLoop_ChangedActivityCancelsTheHeldRequest(string change, NodeState nodeState, NodeBusyReason nodeBusyReason)
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            DelayCall delayCall = await heartbeatHarness.WatchAsync();

            switch (change)
            {
                case "Paused":
                    heartbeatHarness.Settings = new NodeSettingOptions() { Paused = true };
                    break;

                case "OnBattery":
                    heartbeatHarness.Machine.OnBattery = true;
                    break;

                case "UserActive":
                    heartbeatHarness.Settings = new NodeSettingOptions() { OnlyWhenIdle = true };
                    heartbeatHarness.Machine.Idle = TimeSpan.FromSeconds(1);
                    break;

                default:
                    heartbeatHarness.Machine.Available = 4095;
                    break;
            }

            int changes = heartbeatHarness.Changes;
            heartbeatHarness.End(delayCall);

            await heartbeatCall.Finished.Task.WaitAsync(HeartbeatStepTimeout);
            Assert.True(heartbeatCall.CancellationToken.IsCancellationRequested);

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(0, heartbeatCall.Wait);
            Assert.Equal(nodeState, heartbeatCall.Request.State);
            Assert.Equal(nodeBusyReason, heartbeatCall.Request.BusyReason);
            Assert.Equal(nodeState, heartbeatHarness.Loop.NodeState);
            Assert.Equal(nodeBusyReason, heartbeatHarness.Loop.NodeBusyReason);
            Assert.True(heartbeatHarness.Changes > changes);
            Assert.Equal(1, heartbeatHarness.MaxInFlight);
        }

        /// <summary>
        /// Verifies that a changed processor load and free memory that stays above the threshold never cancel a held request (04 §3.5).
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_ChangedLoadKeepsTheHeldRequest()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            for (int i = 0; i < 3; i++)
            {
                DelayCall delayCall = await heartbeatHarness.WatchAsync();
                heartbeatHarness.Machine.Cpu = 30 * (i + 1);
                heartbeatHarness.Machine.Available = 30000 - (i * 5000);
                heartbeatHarness.End(delayCall);
            }

            await heartbeatHarness.WatchAsync();
            Assert.False(heartbeatCall.CancellationToken.IsCancellationRequested);
            Assert.False(heartbeatCall.Finished.Task.IsCompleted);
            Assert.False(heartbeatHarness.HasHeartbeat());
        }

        /// <summary>
        /// Verifies that a signal ends the pause between two plain heartbeats, so that a resumed machine reports at once.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_SignalEndsThePause()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Settings = new NodeSettingOptions() { Paused = true };
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(0, heartbeatCall.Wait);
            heartbeatCall.Answer(HeartbeatResult());

            DelayCall delayCall = await heartbeatHarness.PauseAsync();
            Assert.Equal(TimeSpan.FromSeconds(15), delayCall.Delay);

            heartbeatHarness.Settings = new NodeSettingOptions();
            heartbeatHarness.Loop.Signal();

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(10, heartbeatCall.Wait);
            Assert.Equal(NodeState.Idle, heartbeatCall.Request.State);
            Assert.True(delayCall.CancellationToken.IsCancellationRequested);
        }

        /// <summary>
        /// Verifies that a server which answers long polls at once causes no tight loop: one second after the first such answer, the plain interval after every further one, and at once again after a held one.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_EarlyAnswersDoNotLoop()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            foreach (double seconds in new double[] { 1, 15, 15 })
            {
                HeartbeatCall heartbeatCall_Early = await heartbeatHarness.HeartbeatAsync();
                Assert.Equal(10, heartbeatCall_Early.Wait);
                heartbeatCall_Early.Answer(HeartbeatResult(jobAvailable: true));

                DelayCall delayCall = await heartbeatHarness.PauseAsync();
                Assert.Equal(TimeSpan.FromSeconds(seconds), delayCall.Delay);
                Assert.False(heartbeatHarness.HasHeartbeat());
                heartbeatHarness.End(delayCall);
            }

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());

            // No pause after the held one, and the count of early answers starts over.
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            heartbeatCall.Answer(HeartbeatResult());
            Assert.Equal(TimeSpan.FromSeconds(1), (await heartbeatHarness.PauseAsync()).Delay);
        }

        /// <summary>
        /// Verifies that the specification is sent only until the server has it, again when the server asks, after a failed or cancelled send and after a change, and that it is collected again after a resume and after ten minutes only.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_SpecificationIsSentWhenItChangedOrIsAskedFor()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            // Refused by the server: the next one carries it again.
            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.NotNull(heartbeatCall.Request.Specification);
            heartbeatCall.Refuse(500);
            heartbeatHarness.End(await heartbeatHarness.PauseAsync());

            // Cancelled for a signal: again.
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.NotNull(heartbeatCall.Request.Specification);
            heartbeatHarness.Loop.Signal();

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.NotNull(heartbeatCall.Request.Specification);
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Null(heartbeatCall.Request.Specification);
            Assert.NotNull(heartbeatCall.Request.SpecificationHash);
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult(specificationRequested: true));

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.NotNull(heartbeatCall.Request.Specification);
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());

            // A change of the disk is not seen before the specification is collected again.
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Null(heartbeatCall.Request.Specification);
            int calls = heartbeatHarness.Machine.SpecificationCalls;
            heartbeatHarness.Machine.FreeDiskGiB = 100;
            heartbeatHarness.Loop.Signal();

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Null(heartbeatCall.Request.Specification);
            Assert.Equal(calls, heartbeatHarness.Machine.SpecificationCalls);
            heartbeatHarness.Loop.Signal(true);

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(calls + 1, heartbeatHarness.Machine.SpecificationCalls);
            Assert.Equal(100, heartbeatCall.Request.Specification!.FreeDiskGiB);
            Assert.Equal(DiGi.Node.Query.SpecificationHash(heartbeatCall.Request.Specification), heartbeatCall.Request.SpecificationHash);
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());

            // Ten minutes later it is read again; unchanged, it is not sent.
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            heartbeatHarness.Clock.UtcNow += Timing.SpecificationAge;
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(calls + 2, heartbeatHarness.Machine.SpecificationCalls);
            Assert.Null(heartbeatCall.Request.Specification);
        }

        /// <summary>
        /// Verifies that a 401 drops only the refused token, that a second refusal with a new session waits, longer each time and not shortened by a signal, and that a success starts the count over.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_UnauthorizedDoesNotLoopOnNewSessions()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            // A newer session opened while the request was held survives its 401.
            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            heartbeatHarness.NodeSession.Invalidate();
            Assert.Equal("digi_node_2", await heartbeatHarness.NodeSession.GetTokenAsync());
            heartbeatCall.Refuse(401);

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal("digi_node_2", heartbeatCall.Token);
            Assert.Equal(2, heartbeatHarness.Sessions);

            foreach (double seconds in new double[] { 5, 10, 20 })
            {
                heartbeatCall.Refuse(401);

                DelayCall delayCall = await heartbeatHarness.PauseAsync();
                Assert.Equal(TimeSpan.FromSeconds(seconds), delayCall.Delay);
                Assert.False(heartbeatHarness.Loop.IsDelivered);

                int requests = heartbeatHarness.SessionRequests;
                heartbeatHarness.Loop.Signal();
                await Task.Delay(SignalReaction);
                Assert.False(delayCall.CancellationToken.IsCancellationRequested);
                Assert.False(heartbeatHarness.HasHeartbeat());
                Assert.Equal(requests, heartbeatHarness.SessionRequests);

                heartbeatHarness.End(delayCall);
                heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            }

            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            int sessions = heartbeatHarness.Sessions;
            heartbeatCall.Refuse(401);

            // The first refusal after a success is answered with a new session at once.
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(sessions + 1, heartbeatHarness.Sessions);
        }

        /// <summary>
        /// Verifies the pauses of an unreachable server: doubled from five seconds and shortened by at most a fifth, a Retry-After waited out in full whatever is signalled and capped at an hour, the last answer kept, and five seconds again after a success.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_OfflineBackoffAndRetryAfter()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult(problemReportAddress: "problems@example.test"));
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();

            DelayCall delayCall;
            foreach (double seconds in new double[] { 5, 10, 20 })
            {
                heartbeatCall.Refuse(500);
                delayCall = await heartbeatHarness.PauseAsync();
                Assert.InRange(delayCall.Delay.TotalSeconds, seconds * 0.8, seconds);
                Assert.False(heartbeatHarness.Loop.IsDelivered);
                Assert.Equal("problems@example.test", heartbeatHarness.Loop.NodeHeartbeatResult!.ProblemReportAddress);
                Assert.False(heartbeatHarness.HasHeartbeat());
                heartbeatHarness.End(delayCall);
                heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            }

            // The connection fails without an answer: the same backoff.
            heartbeatCall.Response.TrySetException(new HttpRequestException("No route."));
            delayCall = await heartbeatHarness.PauseAsync();
            Assert.InRange(delayCall.Delay.TotalSeconds, 32, 40);
            heartbeatHarness.End(delayCall);
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();

            // A Retry-After shorter than the backoff: waited out, then a signal may end the rest.
            heartbeatCall.Refuse(503, TimeSpan.FromSeconds(10));
            delayCall = await heartbeatHarness.PauseAsync();
            Assert.Equal(TimeSpan.FromSeconds(10), delayCall.Delay);
            heartbeatHarness.Loop.Signal();
            await Task.Delay(SignalReaction);
            Assert.False(delayCall.CancellationToken.IsCancellationRequested);
            Assert.False(heartbeatHarness.HasHeartbeat());
            heartbeatHarness.End(delayCall);
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();

            // A longer one is the whole pause, and never more than an hour.
            foreach ((double retryAfter, double expected) in new (double, double)[] { (900, 900), (18000, 3600) })
            {
                heartbeatCall.Refuse(429, TimeSpan.FromSeconds(retryAfter));
                delayCall = await heartbeatHarness.PauseAsync();
                Assert.Equal(TimeSpan.FromSeconds(expected), delayCall.Delay);
                heartbeatHarness.Loop.Signal();
                await Task.Delay(SignalReaction);
                Assert.False(delayCall.CancellationToken.IsCancellationRequested);
                Assert.False(heartbeatHarness.HasHeartbeat());
                heartbeatHarness.End(delayCall);
                heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            }

            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.True(heartbeatHarness.Loop.IsDelivered);

            heartbeatCall.Refuse(500);
            Assert.InRange((await heartbeatHarness.PauseAsync()).Delay.TotalSeconds, 4, 5);
        }

        /// <summary>
        /// Verifies that without a session no heartbeat is sent, that a signal asks for no session while the session waits, and that the heartbeat starts once a session opens.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_WaitsForASession()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.SessionStatus = 503;
            heartbeatHarness.Start();

            DelayCall delayCall = await heartbeatHarness.PauseAsync();
            Assert.InRange(delayCall.Delay.TotalSeconds, 1, 5);
            Assert.False(heartbeatHarness.Loop.IsDelivered);
            Assert.Equal(1, heartbeatHarness.SessionRequests);

            heartbeatHarness.Loop.Signal();
            delayCall = await heartbeatHarness.PauseAsync();
            Assert.Equal(1, heartbeatHarness.SessionRequests);
            Assert.False(heartbeatHarness.HasHeartbeat());

            heartbeatHarness.SessionStatus = 200;
            heartbeatHarness.End(delayCall);

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal("digi_node_1", heartbeatCall.Token);
        }

        /// <summary>
        /// Verifies that an answer asking for a newer version and a 426 show as update required, keep the machine heartbeating and end with the next answer that does not ask, and that the Windows build and the problem report address of the answer are kept.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_UpdateRequiredAndWindowsTooOld()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult(code: DiGi.Node.Constants.NodeErrorCode.UpdateRequired, minimumVersion: "9.9.9", minimumWindowsBuild: 26200, problemReportAddress: "problems@example.test"));

            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.True(heartbeatHarness.Loop.IsUpdateRequired);
            Assert.Equal("9.9.9", heartbeatHarness.Loop.MinimumVersion);
            Assert.Equal(NodeSessionState.UpdateRequired, Query.ConnectionState(heartbeatHarness.NodeSession.State, heartbeatHarness.Loop.IsDelivered, heartbeatHarness.Loop.IsUpdateRequired));
            Assert.Equal("problems@example.test", heartbeatHarness.Loop.NodeHeartbeatResult!.ProblemReportAddress);
            Assert.True(Query.IsWindowsTooOld(heartbeatHarness.Loop.NodeSpecification!.OsBuild, heartbeatHarness.Loop.NodeHeartbeatResult.MinimumWindowsBuild));

            // A minimum version alone, without the code, asks for nothing.
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult(minimumVersion: "0.1.0", minimumWindowsBuild: 26100));
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.False(heartbeatHarness.Loop.IsUpdateRequired);
            Assert.Null(heartbeatHarness.Loop.MinimumVersion);
            Assert.False(Query.IsWindowsTooOld(heartbeatHarness.Loop.NodeSpecification!.OsBuild, heartbeatHarness.Loop.NodeHeartbeatResult!.MinimumWindowsBuild));

            heartbeatCall.Response.TrySetResult(JsonAnswer(426, new NodeUpdateRequiredResult(DiGi.Node.Constants.NodeErrorCode.UpdateRequired, "Update.", "8.8.8")));

            DelayCall delayCall = await heartbeatHarness.PauseAsync();
            Assert.Equal(Timing.LongestRetry, delayCall.Delay);
            Assert.True(heartbeatHarness.Loop.IsUpdateRequired);
            Assert.Equal("8.8.8", heartbeatHarness.Loop.MinimumVersion);
            Assert.True(heartbeatHarness.Loop.IsDelivered);

            heartbeatHarness.End(delayCall);
            heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());
            await heartbeatHarness.HeartbeatAsync();
            Assert.False(heartbeatHarness.Loop.IsUpdateRequired);
        }

        /// <summary>
        /// Verifies that a computer that cannot be read neither ends the loop nor leaves a held request behind.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_SurvivesAMachineThatThrows()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Machine.Failures = 1;
            heartbeatHarness.Start();

            DelayCall delayCall = await heartbeatHarness.PauseAsync();
            Assert.InRange(delayCall.Delay.TotalSeconds, 4, 5);
            heartbeatHarness.End(delayCall);

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            DelayCall delayCall_Watch = await heartbeatHarness.WatchAsync();
            heartbeatHarness.Machine.Failures = 1;
            heartbeatHarness.End(delayCall_Watch);

            await heartbeatCall.Finished.Task.WaitAsync(HeartbeatStepTimeout);
            Assert.True(heartbeatCall.CancellationToken.IsCancellationRequested);

            delayCall = await heartbeatHarness.PauseAsync();
            Assert.False(heartbeatHarness.HasHeartbeat());
            heartbeatHarness.End(delayCall);

            await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(1, heartbeatHarness.MaxInFlight);
        }

        /// <summary>
        /// Verifies that the cancellation ends the loop while a request is held, and cancels the request.
        /// </summary>
        [Fact]
        public async Task NodeHeartbeatLoop_CancellationEndsAHeldRequest()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();

            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            heartbeatHarness.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => heartbeatHarness.Task.WaitAsync(HeartbeatStepTimeout));
            await heartbeatCall.Finished.Task.WaitAsync(HeartbeatStepTimeout);
            Assert.True(heartbeatCall.CancellationToken.IsCancellationRequested);
        }
    }
}
