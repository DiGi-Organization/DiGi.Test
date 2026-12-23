using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.WebAPI.Classes;
using DiGi.Node.WebAPI.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        // A step of the server that does what a fact wants.
        private sealed class FactServerStep(TimeSpan timeout, Func<NodeServerStepContext, CancellationToken, Task<NodeServerStepResult>> func) : INodeServerStep
        {
            public PackageManifest PackageManifest { get; } = new(
                "server.fact",
                "1.0.0",
                PackageTrust.System,
                PackageKind.Step,
                1,
                null,
                null,
                null,
                null,
                NodeSandboxMode.Undefined,
                null,
                null,
                null,
                null,
                null,
                null,
                packagePorts_Input: [new PackagePort("results", NodeArtifactKind.Undefined, PackagePortCount.Many, null, null)],
                packagePorts_Output: [new PackagePort("results", NodeArtifactKind.Undefined, PackagePortCount.Many, null, null)]);

            public TimeSpan Timeout => timeout;

            public Task<NodeServerStepResult> ExecuteAsync(NodeServerStepContext nodeServerStepContext, CancellationToken cancellationToken) => func(nodeServerStepContext, cancellationToken);
        }

        private static NodeServerStepItem FactItem(int userId, Func<CancellationToken, Task<IActionResult>>? func = null)
        {
            return new NodeServerStepItem(userId, Guid.NewGuid(), func ?? (_ => Task.FromResult<IActionResult>(new OkResult())));
        }

        private static NodeServerStepService FactServerStepService(NodeWebAPIHost nodeWebAPIHost, NodeServerStepQueue nodeServerStepQueue)
        {
            return new NodeServerStepService(nodeWebAPIHost.Converter, nodeWebAPIHost.ServiceState, nodeServerStepQueue, new NodeWorkflowSignal(), nodeWebAPIHost.HeartbeatSignal);
        }

        // Starts a workflow of one server step straight in the database, and looks at it once.
        private static async Task<Guid> StartFactStepAsync(NodeWebAPIHost nodeWebAPIHost, NodeUser nodeUser, string sha256, NodeServerStepQueue nodeServerStepQueue)
        {
            NodeWorkflow nodeWorkflow = new("fact", "1.0.0", null, [new NodeWorkflowStep("fact", "server.fact", "1.0.0", [new NodeWorkflowInput("results", "$params.models")], null, null, false)], null);
            NodeWorkflowRun nodeWorkflowRun = new(Guid.NewGuid(), nodeUser, null, nodeWorkflow, "hash", $"{{\"models\":\"{sha256}\"}}", NodeJobTarget.OwnNodes, null, NodeJobCreator.User, new Dictionary<string, string>() { ["fact"] = "server.fact@1.0.0" });
            Assert.NotNull((await nodeWebAPIHost.Converter.InsertNodeWorkflowAsync(nodeWorkflowRun, 0)).WorkflowId);
            Assert.Equal(NodeWorkflowStatus.Running, await nodeWebAPIHost.Converter.RunNodeWorkflowAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.HeartbeatSignal, nodeServerStepQueue, TimeProvider.System, nodeWorkflowRun.Id));
            return nodeWorkflowRun.Id;
        }

        /// <summary>
        /// Verifies the order of the server steps: the accounts take turns, only so many wait for each, the same work waits once also while it runs, and the answer about an upload stays until it was read or its time is over.
        /// </summary>
        [Fact]
        public async Task NodeServerStepQueue_Turns()
        {
            NodeServerStepQueue nodeServerStepQueue = new([], TimeProvider.System);
            NodeServerStepItem[] items = [FactItem(1), FactItem(1), FactItem(1), FactItem(2), FactItem(3), FactItem(2)];
            foreach (NodeServerStepItem item in items)
            {
                Assert.Same(item, nodeServerStepQueue.Enqueue(item, 3));
            }

            Assert.Null(nodeServerStepQueue.Enqueue(FactItem(1), 3));
            Assert.Same(items[0], nodeServerStepQueue.Enqueue(items[0], 3));

            List<NodeServerStepItem> read = [];
            await foreach (NodeServerStepItem item in nodeServerStepQueue.ReadAllAsync())
            {
                read.Add(item);
                if (read.Count == items.Length)
                {
                    break;
                }
            }

            Assert.Equal([items[0], items[3], items[4], items[1], items[5], items[2]], read);

            // Running, then ended: it is found by its own account only, and once.
            string key = items[0].Key;
            Assert.Same(items[0], nodeServerStepQueue.Find(key, 1));
            nodeServerStepQueue.End(items[0]);
            Assert.Same(items[0], nodeServerStepQueue.Find(key, 1));
            Assert.Null(nodeServerStepQueue.Find(key, 2));
            nodeServerStepQueue.Forget(items[0]);
            Assert.Null(nodeServerStepQueue.Find(key, 1));

            NodeServerStepItem item_Workflow = new(1, Guid.NewGuid(), "a", "server.fact@1.0.0");
            Assert.Same(item_Workflow, nodeServerStepQueue.Enqueue(item_Workflow, 1));
            nodeServerStepQueue.End(item_Workflow);
            Assert.Null(nodeServerStepQueue.Find(item_Workflow.Key, 1));
        }

        /// <summary>
        /// Verifies that the work of a server step, with what it awaits and starts on its own scheduler, runs on at most the given number of threads, of below-normal priority.
        /// </summary>
        [Fact]
        public async Task NodeServerStepScheduler_Threads()
        {
            using NodeServerStepScheduler nodeServerStepScheduler = new(2);
            int running = 0;
            int maximum = 0;
            List<ThreadPriority> threadPriorities = await Task.Factory.StartNew(async () =>
            {
                List<ThreadPriority> result = [Thread.CurrentThread.Priority];
                await Task.Yield();
                result.Add(Thread.CurrentThread.Priority);
                result.AddRange(await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(
                    () =>
                    {
                        int count = Interlocked.Increment(ref running);
                        InterlockedMaximum(ref maximum, count);
                        Thread.Sleep(20);
                        Interlocked.Decrement(ref running);
                        return Thread.CurrentThread.Priority;
                    },
                    CancellationToken.None,
                    TaskCreationOptions.None,
                    TaskScheduler.Current))));
                return result;
            }, CancellationToken.None, TaskCreationOptions.None, nodeServerStepScheduler).Unwrap();

            Assert.All(threadPriorities, x => Assert.Equal(ThreadPriority.BelowNormal, x));
            Assert.Equal(10, threadPriorities.Count);
            Assert.InRange(maximum, 1, 2);

            static void InterlockedMaximum(ref int target, int value)
            {
                int current = target;
                while (current < value && Interlocked.CompareExchange(ref target, value, current) is int previous && previous != current)
                {
                    current = previous;
                }
            }
        }

        /// <summary>
        /// Proves that two steps never run at once, that a step has the threads of the setting, that nothing starts while the disk is nearly full, and that work that fails does not stop the ones behind it.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeServerStepService_OneAtATime()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeServerStepQueue nodeServerStepQueue = nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>();
            int running = 0;
            int started = 0;
            List<int> counts = [];
            List<int> threadCounts = [];
            async Task<IActionResult> RunAsync(CancellationToken cancellationToken)
            {
                started++;
                counts.Add(Interlocked.Increment(ref running));
                threadCounts.Add(TaskScheduler.Current.MaximumConcurrencyLevel);
                await Task.Delay(30, cancellationToken);
                Interlocked.Decrement(ref running);
                return new OkResult();
            }

            nodeWebAPIHost.ServiceState.StorageState = NodeStorageState.Full;
            List<NodeServerStepItem> items = [FactItem(1, _ => throw new InvalidOperationException("fact")), .. Enumerable.Range(0, 4).Select(x => FactItem(x % 2, RunAsync))];
            items.ForEach(x => Assert.NotNull(nodeServerStepQueue.Enqueue(x, 20)));
            await Task.Delay(500);
            Assert.Equal(0, started);
            Assert.False(items[0].Completion.Task.IsCompleted);

            nodeWebAPIHost.ServiceState.StorageState = NodeStorageState.Available;
            IActionResult?[] actionResults = await Task.WhenAll(items.Select(x => x.Completion.Task)).WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal(503, Assert.IsAssignableFrom<ContentResult>(actionResults[0]).StatusCode);
            Assert.All(actionResults.Skip(1), x => Assert.IsType<OkResult>(x));
            Assert.Equal([1, 1, 1, 1], counts);
            Assert.All(threadCounts, x => Assert.Equal(Math.Max(1, Environment.ProcessorCount * 25 / 100), x));
        }

        /// <summary>
        /// Proves how a step of a workflow ends: one that takes too long or throws fails its workflow, the third failure in a row tells the operator, and a cancelled workflow and the stop of everything stop the step within seconds and store nothing of it.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeServerStepService_TimeoutAndStop()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}");

            NodeServerStepQueue nodeServerStepQueue_Timeout = new([new FactServerStep(TimeSpan.FromMilliseconds(50), async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new InvalidOperationException();
            })], TimeProvider.System);
            using (NodeServerStepService nodeServerStepService = FactServerStepService(nodeWebAPIHost, nodeServerStepQueue_Timeout))
            {
                await nodeServerStepService.StartAsync(CancellationToken.None);
                for (int i = 1; i <= 3; i++)
                {
                    Guid workflowId = await StartFactStepAsync(nodeWebAPIHost, nodeUser, sha256, nodeServerStepQueue_Timeout);
                    await WaitForAsync(npgsqlConnection, $"SELECT concat_ws(',', status, reason) FROM node.workflow WHERE id = '{workflowId}'", $"11,{(int)NodeJobReason.Timeout}");
                }

                await WaitForAsync(npgsqlConnection, $"SELECT count(*) FROM node.alarm WHERE key = '{AlarmKey.ServerStepFailed}.server.fact@1.0.0' AND over_at IS NULL", "1");
                await nodeServerStepService.StopAsync(CancellationToken.None);
            }

            foreach (bool isCanceled in new[] { true, false })
            {
                TaskCompletionSource taskCompletionSource_Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource taskCompletionSource_Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
                NodeServerStepQueue nodeServerStepQueue = new([new FactServerStep(TimeSpan.FromMinutes(1), async (_, cancellationToken) =>
                {
                    taskCompletionSource_Started.TrySetResult();
                    using CancellationTokenRegistration cancellationTokenRegistration = cancellationToken.Register(() => taskCompletionSource_Stopped.TrySetResult());
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    throw new InvalidOperationException();
                })], TimeProvider.System);

                using NodeServerStepService nodeServerStepService = FactServerStepService(nodeWebAPIHost, nodeServerStepQueue);
                await nodeServerStepService.StartAsync(CancellationToken.None);
                Guid workflowId = await StartFactStepAsync(nodeWebAPIHost, nodeUser, sha256, nodeServerStepQueue);
                await taskCompletionSource_Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

                if (isCanceled)
                {
                    await nodeWebAPIHost.Converter.CancelNodeWorkflowAsync(workflowId, nodeUser.UserId);
                }
                else
                {
                    await ExecuteAsync(npgsqlConnection, "INSERT INTO node.service_stop (id, stop_reason) VALUES (gen_random_uuid(), 'fact')");
                }

                await taskCompletionSource_Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await WaitForAsync(npgsqlConnection, $"SELECT concat_ws(',', w.status, s.status, s.outputs IS NULL) FROM node.workflow w JOIN node.workflow_step s ON s.workflow_id = w.id WHERE w.id = '{workflowId}'", isCanceled ? "12,12,t" : "3,1,t");
                await nodeServerStepService.StopAsync(CancellationToken.None);
            }
        }

        /// <summary>
        /// Proves a workflow whose step the server itself runs, through the routes: it needs no machine, its result is what it was given and is marked as output. A step that lost its place with a restart is brought back by the timer.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeResultServerStep_StartToEnd()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await WorkflowHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            string sha256 = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}", "{\"_type\":\"A.B\",\"v\":1}");

            Guid workflowId;
            using (HttpResponseMessage httpResponseMessage = await StartWorkflowAsync(nodeWebAPIHost, token, sha256, name: "result"))
            {
                workflowId = (await ReadAsync<NodeWorkflowStateResult>(httpResponseMessage)).Id;
            }

            await WaitForAsync(npgsqlConnection, $"SELECT status FROM node.workflow WHERE id = '{workflowId}'", "10");
            Assert.Equal($"0,{(int)NodeArtifactRole.Output}", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws(',', (SELECT count(*) FROM node.job), (SELECT role FROM node.artifact_ref WHERE sha256 = '{sha256}'))"));
            using (HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/workflows/{workflowId}", token))
            {
                Assert.Contains(sha256, await httpResponseMessage.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            // Nothing signals this one, as after a restart in the middle of the step.
            NodeWorkflow nodeWorkflow = new("result", "1.0.0", null, [new NodeWorkflowStep("result", ServerStep.Result, "1.0.0", [new NodeWorkflowInput("results", "$params.models")], null, null, false)], null);
            NodeWorkflowRun nodeWorkflowRun = new(Guid.NewGuid(), nodeUser, null, nodeWorkflow, "hash", $"{{\"models\":\"{sha256}\"}}", NodeJobTarget.OwnNodes, null, NodeJobCreator.User, new Dictionary<string, string>() { ["result"] = "server.result@1.0.0" });
            Assert.NotNull((await nodeWebAPIHost.Converter.InsertNodeWorkflowAsync(nodeWorkflowRun, 0)).WorkflowId);
            Assert.NotNull(await nodeWebAPIHost.Converter.StartNodeServerStepAsync(nodeWorkflowRun.Id, "result"));
            Assert.True(await nodeWebAPIHost.Converter.RunNodeSweepAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.SweepState, nodeWebAPIHost.HeartbeatSignal, nodeWebAPIHost.Services.GetRequiredService<DiGi.Node.Interfaces.INodeMailSender>(), nodeWebAPIHost.UserDirectory, TimeProvider.System, nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>()));
            await WaitForAsync(npgsqlConnection, $"SELECT status FROM node.workflow WHERE id = '{nodeWorkflowRun.Id}'", "10");
        }

        /// <summary>
        /// Proves the commit of an upload behind other work: 202 with the time to ask again, the check goes on without the caller, the same commit then gives the artifact or the refusal, and too many waiting ones are refused with 429.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserArtifactsController_CommitWaits()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            const string route = "node/user/artifacts";
            string token = SessionOf(nodeWebAPIHost, nodeWebAPIHost.UserDirectory.CreateUser());
            byte[] content = Encoding.UTF8.GetBytes("a,b");
            List<Guid> uploadIds = [];
            foreach (string sha256 in new[] { ArtifactId(NodeArtifactKind.File, content), new string('0', 64), new string('1', 64) })
            {
                uploadIds.Add(await StartFileAsync(nodeWebAPIHost, route, token, sha256));
                await AssertDoneAsync(PutPartAsync(nodeWebAPIHost, route, token, uploadIds[^1], "1", Gzip(content)));
            }

            await ExecuteAsync(npgsqlConnection, "INSERT INTO node.setting (key, source, value) VALUES ('steps.maxWaiting', 1, 2)");
            NodeServerStepQueue nodeServerStepQueue = nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>();
            nodeServerStepQueue.AnswerTimeout = TimeSpan.FromMilliseconds(50);
            TaskCompletionSource<IActionResult> taskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource taskCompletionSource_Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.NotNull(nodeServerStepQueue.Enqueue(FactItem(-1, _ =>
            {
                taskCompletionSource_Started.SetResult();
                return taskCompletionSource.Task;
            }), 1));
            await taskCompletionSource_Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

            foreach (Guid uploadId in new[] { uploadIds[0], uploadIds[1], uploadIds[0] })
            {
                using HttpResponseMessage httpResponseMessage = await CommitAsync(nodeWebAPIHost, route, token, uploadId);
                Assert.Equal(HttpStatusCode.Accepted, httpResponseMessage.StatusCode);
                Assert.NotNull(httpResponseMessage.Headers.RetryAfter);
                Assert.Equal(uploadId, (await ReadAsync<NodeArtifactUploadResult>(httpResponseMessage, HttpStatusCode.Accepted)).UploadId);
            }

            await AssertRefusedAsync(HttpStatusCode.TooManyRequests, NodeErrorCode.RateLimited, CommitAsync(nodeWebAPIHost, route, token, uploadIds[2]));

            taskCompletionSource.SetResult(new OkResult());
            nodeServerStepQueue.AnswerTimeout = TimeSpan.FromSeconds(20);
            await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact_ref", "1");
            using (HttpResponseMessage httpResponseMessage = await CommitAsync(nodeWebAPIHost, route, token, uploadIds[0]))
            {
                Assert.Equal(ArtifactId(NodeArtifactKind.File, content), (await ReadAsync<NodeArtifactResult>(httpResponseMessage)).Sha256);
            }

            // Its upload is gone by now, and the reason is told all the same, once.
            await WaitForAsync(npgsqlConnection, $"SELECT count(*) FROM node.artifact_upload WHERE id = '{uploadIds[1]}'", "0");
            await AssertRefusedAsync(HttpStatusCode.BadRequest, NodeErrorCode.InvalidRequest, CommitAsync(nodeWebAPIHost, route, token, uploadIds[1]));
            await AssertRefusedAsync(HttpStatusCode.NotFound, NodeErrorCode.NotFound, CommitAsync(nodeWebAPIHost, route, token, uploadIds[1]));
        }

        /// <summary>
        /// Proves that the timer deletes the file of an artifact when the last account no longer holds it, and once a day files that belong to no artifact; and that nothing is taken for deleted while the folder is not there.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSweep_ArtifactFiles()
        {
            (NodeWebAPIHost nodeWebAPIHost, NpgsqlConnection npgsqlConnection) = await ArtifactHostAsync();
            await using NodeWebAPIHost nodeWebAPIHost_Dispose = nodeWebAPIHost;
            await using NpgsqlConnection npgsqlConnection_Dispose = npgsqlConnection;
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string sha256_Over = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\"}");
            string sha256_Shared = await StoreCollectionAsync(npgsqlConnection, nodeUser, "{\"_type\":\"A.B\",\"v\":1}");
            string path_Orphan = Path.Combine(artifactsDirectory, "ab", "ab" + new string('0', 62) + ".gz");
            Directory.CreateDirectory(Path.GetDirectoryName(path_Orphan)!);
            await File.WriteAllBytesAsync(path_Orphan, [1]);
            await ExecuteAsync(npgsqlConnection,
                $"UPDATE node.artifact_ref SET expires_at = now(), released_at = now() - interval '91 days'; " +
                $"INSERT INTO node.artifact_ref (owner_user_id, sha256, role) VALUES ({nodeUser_Other.UserId}, '{sha256_Shared}', 1);");

            Assert.Equal(1, await nodeWebAPIHost.Converter.SweepNodeArtifactsAsync(artifactsDirectory, false));
            Assert.Equal((false, true, true), (Exists(sha256_Over), Exists(sha256_Shared), File.Exists(path_Orphan)));
            Assert.Equal(sha256_Shared, await ScalarAsync(npgsqlConnection, "SELECT string_agg(sha256, ',') FROM node.artifact"));

            Assert.Equal(1, await nodeWebAPIHost.Converter.SweepNodeArtifactsAsync(artifactsDirectory, true));
            Assert.Equal((true, false), (Exists(sha256_Shared), File.Exists(path_Orphan)));

            await ExecuteAsync(npgsqlConnection, "DELETE FROM node.artifact_ref");
            Assert.Equal(0, await nodeWebAPIHost.Converter.SweepNodeArtifactsAsync(Path.Combine(artifactsDirectory, "gone"), true));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact"));

            // The daily work of the timer finds it, whoever let it go.
            Assert.True(await nodeWebAPIHost.Converter.RunNodeSweepAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.SweepState, nodeWebAPIHost.HeartbeatSignal, nodeWebAPIHost.Services.GetRequiredService<DiGi.Node.Interfaces.INodeMailSender>(), nodeWebAPIHost.UserDirectory, TimeProvider.System, nodeWebAPIHost.Services.GetRequiredService<NodeServerStepQueue>()));
            Assert.Equal(("0", false), (await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.artifact"), Exists(sha256_Shared)));

            static bool Exists(string sha256) => File.Exists(Path.Combine(artifactsDirectory, sha256[..2], sha256 + ".gz"));
        }
    }
}
