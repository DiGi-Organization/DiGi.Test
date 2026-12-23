using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Interfaces;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Against the real routes: the heartbeat says a job waits, the tray claims and starts it, reports its progress and delivers its result; a second job is canceled on the web and ends as canceled.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobServer_ClaimProgressCompleteAndCancelFromTheWeb()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;
            Guid jobId = await nodeServerFixture.OfferJobAsync(nodeId);

            await using NodeServerTray nodeServerTray = NodeServerTray.Start(nodeServerFixture);
            FakeNodeWorker fakeNodeWorker = await nodeServerTray.WorkerAsync(jobId);
            await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Running);

            fakeNodeWorker.Report(1, 4, "one of four");
            await UntilJobValueAsync(nodeServerFixture, $"SELECT progress_current FROM node.job WHERE id = '{jobId}'", 1);

            fakeNodeWorker.Complete("{\"done\":4}");
            await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Succeeded);
            await UntilAsync(() => nodeServerTray.NodeJobManager.HeldJobs().Count == 0);

            Guid jobId_Canceled = await nodeServerFixture.OfferJobAsync(nodeId);
            nodeServerTray.NodeHeartbeatLoop.Signal();
            FakeNodeWorker fakeNodeWorker_Canceled = await nodeServerTray.WorkerAsync(jobId_Canceled);
            fakeNodeWorker_Canceled.CompletesOnCancel = true;
            await UntilJobAsync(nodeServerFixture, jobId_Canceled, NodeJobStatus.Running);

            await nodeServerFixture.CancelJobAsync(jobId_Canceled);
            fakeNodeWorker_Canceled.Report(1, 4);
            await UntilJobAsync(nodeServerFixture, jobId_Canceled, NodeJobStatus.Canceled);

            Assert.Equal(1, fakeNodeWorker_Canceled.Cancels);
            Assert.False(fakeNodeWorker_Canceled.IsKilled);
        }

        /// <summary>
        /// Against the real routes and the real clock: removing the machine on the web kills its worker within 5 seconds of the first refused request (07 §9) without asking it to stop first, and nothing of the job stays. A full machine asks every 5 seconds, so all of it takes at most 10.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobServer_RemovedMachineKillsItsWorker()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;
            Guid jobId = await nodeServerFixture.OfferJobAsync(nodeId);

            await using NodeServerTray nodeServerTray = NodeServerTray.Start(nodeServerFixture, isRealTime: true);
            FakeNodeWorker fakeNodeWorker = await nodeServerTray.WorkerAsync(jobId);
            await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Running);

            // Only a refused request makes the tray ask for a new challenge this early.
            int count = challenges();
            await nodeServerFixture.RemoveMachineAsync(nodeId);
            Stopwatch stopwatch = Stopwatch.StartNew();
            await UntilAsync(() => challenges() > count, 20);
            TimeSpan refused = stopwatch.Elapsed;
            await UntilAsync(() => fakeNodeWorker.IsKilled, 40);
            TimeSpan killed = stopwatch.Elapsed;

            Assert.True(killed - refused < TimeSpan.FromSeconds(5) && killed < TimeSpan.FromSeconds(10), $"Refused after {refused.TotalSeconds:0.0} s, the worker was killed after {killed.TotalSeconds:0.0} s.");
            Assert.Equal(0, fakeNodeWorker.Cancels);
            await UntilAsync(() => nodeServerTray.NodeJobManager.HeldJobs().Count == 0 && !nodeServerTray.NodeJobManager.IsRunning);

            int challenges()
            {
                return nodeServerTray.NodeFaultHandler.Routes.ToArray().Count(x => x.Contains("node/session/challenge", StringComparison.Ordinal));
            }
        }

        /// <summary>
        /// Against the real routes: sleep gives the job up and waking takes it back under the same claim; a shutdown keeps the journal and the next start resumes the job under a new claim and completes it.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeJobServer_SleepShutdownAndResume()
        {
            await using NodeServerFixture nodeServerFixture = await NodeServerFixture.CreateAsync();
            Skip.IfNot(nodeServerFixture.Host.HasDatabase, NodeDatabaseSkipReason);
            Guid nodeId = (await nodeServerFixture.PairAsync()).NodeId!.Value;
            Guid jobId = await nodeServerFixture.OfferJobAsync(nodeId);

            Guid claimId;
            await using (NodeServerTray nodeServerTray = NodeServerTray.Start(nodeServerFixture))
            {
                FakeNodeWorker fakeNodeWorker = await nodeServerTray.WorkerAsync(jobId);
                await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Running);
                claimId = Assert.Single(nodeServerTray.NodeJobManager.HeldJobs()).ClaimId;

                await nodeServerTray.NodeJobManager.SuspendAsync();
                await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Interrupted);
                nodeServerTray.NodeJobManager.Wake();
                await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Running);
                Assert.Equal(claimId, Assert.Single(nodeServerTray.NodeJobManager.HeldJobs()).ClaimId);
                Assert.False(fakeNodeWorker.IsKilled);

                await nodeServerTray.NodeJobManager.ShutdownAsync(NodeJobReason.Shutdown);
                Assert.True(fakeNodeWorker.IsKilled);
                await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Interrupted);
            }

            await using (NodeServerTray nodeServerTray = NodeServerTray.Start(nodeServerFixture))
            {
                FakeNodeWorker fakeNodeWorker = await nodeServerTray.WorkerAsync(jobId);
                await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Running);

                Assert.NotEqual(claimId, Assert.Single(nodeServerTray.NodeJobManager.HeldJobs()).ClaimId);
                Assert.Equal(2, (await nodeServerFixture.JobAsync(jobId)).Attempts);

                fakeNodeWorker.Complete();
                await UntilJobAsync(nodeServerFixture, jobId, NodeJobStatus.Succeeded);
                await UntilAsync(() => nodeServerTray.NodeJobManager.HeldJobs().Count == 0);
            }
        }

        private static async Task UntilJobAsync(NodeServerFixture nodeServerFixture, Guid jobId, NodeJobStatus nodeJobStatus)
        {
            await UntilJobValueAsync(nodeServerFixture, $"SELECT status FROM node.job WHERE id = '{jobId}'", (int)nodeJobStatus);
        }

        private static async Task UntilJobValueAsync(NodeServerFixture nodeServerFixture, string commandText, long value)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            long? result = null;
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                result = await nodeServerFixture.ScalarAsync(commandText) is object @object ? System.Convert.ToInt64(@object, System.Globalization.CultureInfo.InvariantCulture) : null;
                if (result == value)
                {
                    return;
                }

                await Task.Delay(100);
            }

            Assert.Equal(value, result);
        }

        /// <summary>
        /// The jobs and the heartbeat of a tray against the in-process server, with fake workers and a fake run turn. The heartbeat is sent once and then only when signaled.
        /// </summary>
        private sealed class NodeServerTray : IAsyncDisposable
        {
            private readonly CancellationTokenSource cancellationTokenSource = new();

            private readonly NodeSession nodeSession;

            private Task task_Heartbeat = Task.CompletedTask;

            private Task task_Jobs = Task.CompletedTask;

            private NodeServerTray(NodeServerFixture nodeServerFixture, Func<NodeSession, INodeWorkerHost>? func, bool isRealTime)
            {
                (NodeWebAPIClient nodeWebAPIClient, NodeFaultHandler) = nodeServerFixture.Client();
                FakeNodeMachine fakeNodeMachine = new();
                NodeSettingOptions nodeSettingOptions = new();

                nodeSession = new(nodeServerFixture.KeyStore, nodeWebAPIClient, nodeServerFixture.IdentityPath, isRealTime ? null : nodeServerFixture.Clock);
                NodeJobManager = new(func?.Invoke(nodeSession) ?? FakeNodeWorkerHost, new FakeNodeRunTurn(), fakeNodeMachine, nodeSession, nodeWebAPIClient, nodeServerFixture.DirectoryPath, () => nodeSettingOptions);
                NodeHeartbeatLoop = new(fakeNodeMachine, nodeSession, nodeWebAPIClient, () => nodeSettingOptions, isRealTime ? null : nodeServerFixture.Clock, isRealTime ? null : ParkedDelayAsync, NodeJobManager);
            }

            public FakeNodeWorkerHost FakeNodeWorkerHost { get; } = new();

            public NodeFaultHandler NodeFaultHandler { get; }

            public NodeHeartbeatLoop NodeHeartbeatLoop { get; }

            public NodeJobManager NodeJobManager { get; }

            public static NodeServerTray Start(NodeServerFixture nodeServerFixture, Func<NodeSession, INodeWorkerHost>? func = null, bool isRealTime = false)
            {
                NodeServerTray result = new(nodeServerFixture, func, isRealTime);
                result.task_Jobs = Task.Run(() => result.NodeJobManager.RunAsync(result.cancellationTokenSource.Token));
                result.task_Heartbeat = Task.Run(() => result.NodeHeartbeatLoop.RunAsync(result.cancellationTokenSource.Token));

                return result;
            }

            public async Task<FakeNodeWorker> WorkerAsync(Guid jobId)
            {
                await UntilAsync(() => FakeNodeWorkerHost.Worker(jobId) is not null);

                return FakeNodeWorkerHost.Worker(jobId)!;
            }

            public async ValueTask DisposeAsync()
            {
                await cancellationTokenSource.CancelAsync();
                foreach (Task task in new[] { task_Heartbeat, task_Jobs })
                {
                    try
                    {
                        await task.WaitAsync(TimeSpan.FromSeconds(5));
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }

                NodeJobManager.Dispose();
                nodeSession.Dispose();
                cancellationTokenSource.Dispose();
            }
        }
    }
}