using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Constants;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// With no limit on the number of jobs (0) the machine claims while the reservations leave room in the budget, says it is full then, and claims the next job when one ends.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_SeveralJobsWithinTheBudget()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob[] fakeNodeJobs = [.. Enumerable.Range(0, 3).Select(x => nodeJobHarness.Server.Offer(y => y.Threads = 8))];

            List<FakeNodeWorker> fakeNodeWorkers = await nodeJobHarness.RunJobsAsync(fakeNodeJobs[0], fakeNodeJobs[1]);
            await nodeJobHarness.AdvanceAsync(3);

            Assert.Equal(2, nodeJobHarness.Server.Of("claim").Count);
            Assert.Equal((NodeState.Busy, NodeBusyReason.BudgetFull), nodeJobHarness.Manager.Activity(NodeState.Idle, NodeBusyReason.Undefined));
            Assert.Equal(2, nodeJobHarness.Manager.HeldJobs().Count);

            fakeNodeWorkers[0].Complete();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJobs[2].Id) is not null);

            Assert.Equal(3, nodeJobHarness.Server.Of("claim").Count);
            Assert.False(fakeNodeWorkers[1].IsKilled);
        }

        /// <summary>
        /// MaxConcurrentJobs 1 holds one job, whatever room the budget has; a memory reservation fills the budget as threads do.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_MaxConcurrentJobsAndMemoryBudget()
        {
            await using (NodeJobHarness nodeJobHarness = new())
            {
                nodeJobHarness.Settings = new() { MaxConcurrentJobs = 1 };
                FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
                FakeNodeJob fakeNodeJob_Next = nodeJobHarness.Server.Offer();

                await nodeJobHarness.RunJobsAsync(fakeNodeJob);
                await nodeJobHarness.AdvanceAsync(3);

                Assert.Single(nodeJobHarness.Server.Of("claim"));
                Assert.Equal(NodeJobStatus.Queued, fakeNodeJob_Next.Status);
            }

            await using (NodeJobHarness nodeJobHarness = new())
            {
                FakeNodeJob[] fakeNodeJobs = [.. Enumerable.Range(0, 3).Select(x => nodeJobHarness.Server.Offer(y => y.MemoryMiB = 8192))];

                await nodeJobHarness.RunJobsAsync(fakeNodeJobs[0], fakeNodeJobs[1]);
                await nodeJobHarness.AdvanceAsync(3);

                Assert.Equal(2, nodeJobHarness.Server.Of("claim").Count);
                Assert.Equal(NodeJobStatus.Queued, fakeNodeJobs[2].Status);
            }
        }

        /// <summary>
        /// A claim that gives nothing is not repeated before the next heartbeat says a job waits.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_EmptyClaimWaitsForTheNextHeartbeat()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(10);
            Assert.Single(nodeJobHarness.Server.Of("claim"));
            Assert.False(nodeJobHarness.RunTurn.IsHeld);

            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            Assert.Equal(2, nodeJobHarness.Server.Of("claim").Count);
        }

        /// <summary>
        /// Nothing is claimed without a host of workers, while the sandbox check is not passed, while paused, while the user is at a machine set to work only when idle, or without the run turn.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_NothingIsClaimedWhenTheMachineMayNot()
        {
            (string Name, bool WithHost, Action<NodeJobHarness> Action)[] cases =
            [
                ("no host", false, x => { }),
                ("sandbox unchecked", true, x => x.Host.SandboxOk = null),
                ("sandbox failed", true, x => x.Host.SandboxOk = false),
                ("paused", true, x => x.Settings = new() { Paused = true }),
                ("user active", true, x => { x.Settings = new() { OnlyWhenIdle = true }; x.Machine.Idle = TimeSpan.FromMinutes(1); }),
                ("on battery", true, x => { x.Machine.OnBattery = true; x.Machine.Battery = 90; }),
                ("low memory", true, x => x.Machine.Available = 4000),
                ("no run turn", true, x => x.RunTurn.CanTake = false)
            ];

            foreach ((string name, bool withHost, Action<NodeJobHarness> action) in cases)
            {
                await using NodeJobHarness nodeJobHarness = new(withHost);
                action(nodeJobHarness);
                nodeJobHarness.Server.Offer();

                nodeJobHarness.Offer();
                await nodeJobHarness.TickAsync();
                await nodeJobHarness.AdvanceAsync(3);

                Assert.True(nodeJobHarness.Server.Requests.Count == 0, name);
                Assert.True(nodeJobHarness.Host.Workers.Count == 0, name);
                Assert.True(nodeJobHarness.Manager.IsWaitingForTurn == (name == "no run turn"), name);
            }
        }

        /// <summary>
        /// The sandbox is checked at the start, without holding the look at the jobs up. Nothing is claimed before it passed; an open answer is checked again after a minute, a failure after an hour, a pass not at all.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_ChecksTheSandboxFirst()
        {
            await using NodeJobHarness nodeJobHarness = new();
            TaskCompletionSource taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
            nodeJobHarness.Host.SandboxOk = null;
            nodeJobHarness.Host.SandboxCheck = () => taskCompletionSource.Task;
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            nodeJobHarness.Offer();

            await nodeJobHarness.TickAsync();
            await nodeJobHarness.AdvanceAsync(2);
            Assert.Equal((1, 0), (nodeJobHarness.Host.SandboxChecks, nodeJobHarness.Server.Requests.Count));

            // The check ends without an answer, and the next one throws, which leaves the answer open too.
            taskCompletionSource.SetResult();
            await nodeJobHarness.AdvanceAsync(1);
            Assert.Equal(1, nodeJobHarness.Host.SandboxChecks);
            nodeJobHarness.Host.SandboxCheck = () => throw new InvalidOperationException("Windows refused.");
            nodeJobHarness.Clock.Advance(Timing.SandboxRetry);
            await nodeJobHarness.TickAsync();
            Assert.Equal(2, nodeJobHarness.Host.SandboxChecks);

            nodeJobHarness.Host.SandboxCheck = () =>
            {
                nodeJobHarness.Host.SandboxOk = false;
                return Task.CompletedTask;
            };
            nodeJobHarness.Clock.Advance(Timing.SandboxRetry);
            await nodeJobHarness.TickAsync();
            Assert.Equal(3, nodeJobHarness.Host.SandboxChecks);

            nodeJobHarness.Host.SandboxCheck = () =>
            {
                nodeJobHarness.Host.SandboxOk = true;
                return Task.CompletedTask;
            };
            nodeJobHarness.Clock.Advance(Timing.SandboxRetry);
            await nodeJobHarness.TickAsync();
            Assert.Equal((3, 0), (nodeJobHarness.Host.SandboxChecks, nodeJobHarness.Server.Requests.Count));

            nodeJobHarness.Clock.Advance(Timing.SandboxRecheck);
            await nodeJobHarness.TickAsync();
            Assert.Equal(4, nodeJobHarness.Host.SandboxChecks);

            await nodeJobHarness.RunJobsAsync(fakeNodeJob);
            nodeJobHarness.Clock.Advance(Timing.SandboxRecheck);
            await nodeJobHarness.TickAsync();
            Assert.Equal(4, nodeJobHarness.Host.SandboxChecks);
        }

        /// <summary>
        /// A machine that waits for the turn of another Windows profile says so, stops waiting when the job is gone, and claims once the turn is free.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_WaitsForTheRunTurn()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.RunTurn.CanTake = false;
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();

            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            Assert.True(nodeJobHarness.Manager.IsWaitingForTurn);
            Assert.Equal((NodeState.Busy, NodeBusyReason.OtherWindowsUser), nodeJobHarness.Manager.Activity(NodeState.Idle, NodeBusyReason.Undefined));

            nodeJobHarness.Offer(false);
            await nodeJobHarness.TickAsync();
            Assert.False(nodeJobHarness.Manager.IsWaitingForTurn);

            nodeJobHarness.RunTurn.CanTake = true;
            await nodeJobHarness.RunJobsAsync(fakeNodeJob);
            Assert.True(nodeJobHarness.RunTurn.IsHeld);
            Assert.False(nodeJobHarness.Manager.IsWaitingForTurn);
        }

        /// <summary>
        /// After 10 minutes with a waiting profile nothing new is taken: the running job ends and the turn is given up.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_TurnIsGivenUpAfterTenMinutes()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (FakeNodeJob _, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync(x => x.LeaseSeconds = 3600);
            nodeJobHarness.RunTurn.IsRequested = true;

            // Most of the ten minutes in one step: the lease above outlives it.
            nodeJobHarness.Clock.Advance(TimeSpan.FromSeconds(590));
            await nodeJobHarness.AdvanceAsync(5);
            Assert.False(nodeJobHarness.Manager.IsWaitingForTurn);

            await nodeJobHarness.AdvanceAsync(10);
            Assert.True(nodeJobHarness.Manager.IsWaitingForTurn);

            int claims = nodeJobHarness.Server.Of("claim").Count;
            nodeJobHarness.Server.Offer();
            nodeJobHarness.Offer();
            await nodeJobHarness.TickAsync();
            Assert.Equal(claims, nodeJobHarness.Server.Of("claim").Count);
            Assert.True(nodeJobHarness.RunTurn.IsHeld);
            Assert.False(fakeNodeWorker.IsKilled);

            fakeNodeWorker.Complete();
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.RunTurn.Releases > 0);
        }

        /// <summary>
        /// Free memory under the minimum only stops claims; under half of it for 60 seconds the newest job alone is interrupted, and it is resumed when there is room again.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_LowMemoryInterruptsTheNewestJobAfterAMinute()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Settings = new() { MinFreeMemoryGiB = 4 };
            FakeNodeJob fakeNodeJob_Old = nodeJobHarness.Server.Offer();
            FakeNodeJob fakeNodeJob_New = nodeJobHarness.Server.Offer();
            List<FakeNodeWorker> fakeNodeWorkers = await nodeJobHarness.RunJobsAsync(fakeNodeJob_Old, fakeNodeJob_New);
            nodeJobHarness.Server.Offer();
            int claims = nodeJobHarness.Server.Of("claim").Count;

            // Half of the minimum is 2048 MiB.
            nodeJobHarness.Machine.Available = 2048;
            nodeJobHarness.Offer();
            await nodeJobHarness.AdvanceAsync(70);
            Assert.Equal(claims, nodeJobHarness.Server.Of("claim").Count);
            Assert.Empty(nodeJobHarness.Server.Of("abandon"));

            nodeJobHarness.Machine.Available = 2000;
            await nodeJobHarness.AdvanceAsync(59);
            nodeJobHarness.Machine.Available = 3000;
            await nodeJobHarness.AdvanceAsync(2);
            nodeJobHarness.Machine.Available = 2000;
            await nodeJobHarness.AdvanceAsync(59);
            Assert.Empty(nodeJobHarness.Server.Of("abandon"));

            await nodeJobHarness.UntilAsync(() => fakeNodeWorkers[1].IsKilled, seconds: 5);
            Assert.False(fakeNodeWorkers[0].IsKilled);
            NodeJobAbandonRequest nodeJobAbandonRequest = new(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body);
            Assert.Equal(NodeJobReason.LowMemory, nodeJobAbandonRequest.Reason);
            Assert.False(nodeJobAbandonRequest.WorkerAlive);
            Assert.Equal(2, nodeJobHarness.Manager.HeldJobs().Count);

            nodeJobHarness.Machine.Available = 30000;
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Workers.Count >= 3);
            Assert.Equal(fakeNodeJob_New.Id, nodeJobHarness.Host.Workers[2].JobId);
            Assert.Equal(2, fakeNodeJob_New.Attempts);
        }

        /// <summary>
        /// On battery a running job goes on at 31 % and is interrupted at 30 %; a level that cannot be read counts as under the line, and RunOnBattery keeps the job at any level.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_BatteryLine()
        {
            foreach (int? batteryPercent in new int?[] { 30, null })
            {
                await using NodeJobHarness nodeJobHarness = new();
                (FakeNodeJob fakeNodeJob, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();

                nodeJobHarness.Machine.OnBattery = true;
                nodeJobHarness.Machine.Battery = 31;
                await nodeJobHarness.AdvanceAsync(10);
                Assert.False(fakeNodeWorker.IsKilled);
                Assert.Empty(nodeJobHarness.Server.Of("abandon"));

                nodeJobHarness.Machine.Battery = batteryPercent;
                await nodeJobHarness.UntilAsync(() => fakeNodeWorker.IsKilled, seconds: 5);
                NodeJobAbandonRequest nodeJobAbandonRequest = new(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body);
                Assert.Equal(NodeJobReason.OnBattery, nodeJobAbandonRequest.Reason);
                Assert.False(nodeJobAbandonRequest.WorkerAlive);

                // It waits while on battery and is taken back on mains power.
                await nodeJobHarness.AdvanceAsync(5);
                Assert.Empty(nodeJobHarness.Server.Of("resume"));
                nodeJobHarness.Machine.OnBattery = false;
                await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Workers.Count == 2);
                Assert.Equal(2, fakeNodeJob.Attempts);
            }

            await using (NodeJobHarness nodeJobHarness = new())
            {
                nodeJobHarness.Settings = new() { RunOnBattery = true };
                (FakeNodeJob _, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
                nodeJobHarness.Machine.OnBattery = true;
                nodeJobHarness.Machine.Battery = 3;
                await nodeJobHarness.AdvanceAsync(5);

                Assert.False(fakeNodeWorker.IsKilled);
                Assert.Empty(nodeJobHarness.Server.Of("abandon"));
            }
        }

        /// <summary>
        /// When the user returns to a machine set to work only when idle, a job on the graphics processor is given up and the others share the small processor cap; both end when the machine is idle again.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_UserReturns()
        {
            await using NodeJobHarness nodeJobHarness = new();
            nodeJobHarness.Settings = new() { OnlyWhenIdle = true, InUseCpuPercent = 10 };
            FakeNodeJob fakeNodeJob_Cpu1 = nodeJobHarness.Server.Offer();
            FakeNodeJob fakeNodeJob_Cpu2 = nodeJobHarness.Server.Offer();
            FakeNodeJob fakeNodeJob_Gpu = nodeJobHarness.Server.Offer();
            nodeJobHarness.Host.Configure = x => x.UsesGpu = x.JobId == fakeNodeJob_Gpu.Id;
            List<FakeNodeWorker> fakeNodeWorkers = await nodeJobHarness.RunJobsAsync(fakeNodeJob_Cpu1, fakeNodeJob_Cpu2, fakeNodeJob_Gpu);

            nodeJobHarness.Machine.Idle = TimeSpan.Zero;
            await nodeJobHarness.UntilAsync(() => fakeNodeWorkers[2].IsKilled, seconds: 5);
            await nodeJobHarness.AdvanceAsync(5);

            Assert.False(fakeNodeWorkers[0].IsKilled);
            Assert.Equal([75, 10], nodeJobHarness.Host.CpuPercents);
            Assert.True(nodeJobHarness.Manager.IsSlowed);
            Assert.Equal(NodeJobReason.UserActive, new NodeJobAbandonRequest(Assert.Single(nodeJobHarness.Server.Of("abandon")).Body).Reason);
            Assert.Empty(nodeJobHarness.Server.Of("resume"));

            nodeJobHarness.Machine.Idle = TimeSpan.FromHours(1);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Workers.Count == 4);

            Assert.False(nodeJobHarness.Manager.IsSlowed);
            Assert.Equal([75, 10, 75], nodeJobHarness.Host.CpuPercents);
            Assert.Equal(fakeNodeJob_Gpu.Id, nodeJobHarness.Host.Workers[3].JobId);
        }

        /// <summary>
        /// A pause stops claims and leaves the running job alone; sleep is held off only while a job runs on mains power and the setting asks for it.
        /// </summary>
        [MediumFact]
        public async Task NodeJobScheduling_PauseKeepsTheRunningJob()
        {
            await using NodeJobHarness nodeJobHarness = new();
            Assert.False(nodeJobHarness.Manager.IsKeepAwakeWanted);
            (FakeNodeJob _, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            Assert.True(nodeJobHarness.Manager.IsKeepAwakeWanted);
            Assert.False(nodeJobHarness.Manager.HasUnrestartableJob);

            int claims = nodeJobHarness.Server.Of("claim").Count;
            nodeJobHarness.Settings = new() { Paused = true };
            nodeJobHarness.Server.Offer();
            nodeJobHarness.Offer();
            await nodeJobHarness.AdvanceAsync(5);

            Assert.Equal(claims, nodeJobHarness.Server.Of("claim").Count);
            Assert.False(fakeNodeWorker.IsKilled);

            nodeJobHarness.Machine.OnBattery = true;
            nodeJobHarness.Settings = new() { RunOnBattery = true };
            Assert.False(nodeJobHarness.Manager.IsKeepAwakeWanted);
            nodeJobHarness.Machine.OnBattery = false;
            nodeJobHarness.Settings = new() { KeepAwakeWhileRunning = false };
            Assert.False(nodeJobHarness.Manager.IsKeepAwakeWanted);
        }
    }
}