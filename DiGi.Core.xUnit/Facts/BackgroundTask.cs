using DiGi.Core.Classes;
using DiGi.Core.Enums;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Core.xUnit
{
    public partial class Facts
    {
        private sealed class TestBackgroundTask : BackgroundTask
        {
            private readonly int delayMs;
            private readonly bool shouldSucceed;

            public TestBackgroundTask(int delayMs = 10, bool shouldSucceed = true)
            {
                this.delayMs = delayMs;
                this.shouldSucceed = shouldSucceed;
            }

            protected override async Task<bool> ExecuteAsync()
            {
                await Task.Delay(delayMs);
                if (!shouldSucceed)
                {
                    throw new InvalidOperationException("Simulated task failure");
                }
                return true;
            }
        }

        private sealed class TestCancelableBackgroundTask : CancelableBackgroundTask
        {
            private readonly int delayMs;

            public TestCancelableBackgroundTask(int delayMs = 100)
            {
                this.delayMs = delayMs;
            }

            protected override async Task<bool> ExecuteAsync(CancellationToken token)
            {
                // Simple loop simulating cancellation awareness
                for (int i = 0; i < delayMs / 10; i++)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Delay(10, token);
                }
                return true;
            }
        }

        private sealed class TestRefusingBackgroundTask : BackgroundTask
        {
            protected override Task<bool> ExecuteAsync()
            {
                // A deliberate refusal: reports failure without throwing, the way a task declining
                // to act does - and the situation the fallback wrap exists for.
                return Task.FromResult(false);
            }
        }

        private sealed class TestTimingOutBackgroundTask : CancelableBackgroundTask
        {
            protected override Task<bool> ExecuteAsync(CancellationToken token)
            {
                // A request timeout: canceled by the HTTP layer, not by the task's own source.
                throw new TaskCanceledException("Request timed out after 20s");
            }
        }

        private sealed class TestTimingOutAfterStopBackgroundTask : CancelableBackgroundTask
        {
            protected override async Task<bool> ExecuteAsync(CancellationToken token)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    // Rethrown without the token, the way a callee's timeout surfaces after a stop.
                    throw new TaskCanceledException();
                }

                return true;
            }
        }

        private sealed class TestUnresponsiveBackgroundTask : CancelableBackgroundTask
        {
            private readonly int delayMs;

            public TestUnresponsiveBackgroundTask(int delayMs)
            {
                this.delayMs = delayMs;
            }

            protected override async Task<bool> ExecuteAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();

                // Deliberately does not tie the delay to the token, so the drain outlives the stop request by a known
                // margin and StopAsync can be observed returning while the run is still finishing (DiGi.Core#15).
                await Task.Delay(delayMs, CancellationToken.None);
                return true;
            }
        }

        private sealed class TestConfigurableBackgroundTask : BackgroundTask
        {
            public bool ShouldSucceed { get; set; } = true;

            protected override Task<bool> ExecuteAsync()
            {
                return Task.FromResult(ShouldSucceed);
            }
        }

        private sealed class TestThrowingRefusalBackgroundTask : BackgroundTask
        {
            protected override Task<bool> ExecuteAsync()
            {
                throw new BackgroundTaskFailureException("A user with the email user@digiproject.uk already exists - no user was created");
            }
        }

        /// <summary>
        /// Tests the successful execution lifecycle of a background task, verifying all state transitions and events.
        /// </summary>
        [Fact]
        public async Task BackgroundTask_Lifecycle_Success()
        {
            TestBackgroundTask task = new(delayMs: 20, shouldSucceed: true);

            bool startingFired = false;
            bool startedFired = false;
            bool stoppingFired = false;
            bool stoppedFired = false;

            task.Starting += (s, e) => startingFired = true;
            task.Started += (s, e) => startedFired = true;
            task.Stopping += (s, e) => stoppingFired = true;
            task.Stopped += (s, e) => stoppedFired = true;

            Assert.Equal(BackgroundTaskStatus.Idle, task.BackgroundTaskStatus);
            Assert.False(task.IsRunning);
            Assert.False(task.IsCompleted);

            task.Start();

            // Should transition to Running immediately
            Assert.True(task.IsRunning || task.IsCompleted);

            // Wait for completion
            int timeoutMs = 1000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);
            Assert.False(task.IsRunning);
            Assert.True(task.IsSucceeded);
            Assert.Null(task.Exception);
            Assert.Equal(BackgroundTaskStatus.Completed, task.BackgroundTaskStatus);

            Assert.True(startingFired);
            Assert.True(startedFired);
            Assert.True(stoppingFired);
            Assert.True(stoppedFired);
            Assert.True(task.ExecutionTimeSpan > System.TimeSpan.Zero);
        }

        /// <summary>
        /// Tests the failed execution lifecycle of a background task, verifying exception capture and final failed state.
        /// </summary>
        [Fact]
        public async Task BackgroundTask_Lifecycle_Failure()
        {
            TestBackgroundTask task = new(delayMs: 10, shouldSucceed: false);

            task.Start();

            int timeoutMs = 1000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);
            Assert.Equal(BackgroundTaskStatus.Failed, task.BackgroundTaskStatus);
            Assert.NotNull(task.Exception);
            Assert.IsType<InvalidOperationException>(task.Exception);
        }

        /// <summary>
        /// Tests that a task reporting failure by returning false without an exception is wrapped in a <see cref="BackgroundTaskFailureException"/>, so its run carries a message the task row can show.
        /// </summary>
        [Fact]
        public async Task BackgroundTask_FailureWithoutException()
        {
            TestRefusingBackgroundTask task = new();

            task.Start();

            int timeoutMs = 1000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);
            Assert.False(task.IsRunning);
            Assert.False(task.IsSucceeded);
            Assert.Equal(BackgroundTaskStatus.Failed, task.BackgroundTaskStatus);

            Assert.NotNull(task.Exception);
            Assert.IsType<BackgroundTaskFailureException>(task.Exception);
            Assert.False(string.IsNullOrWhiteSpace(task.Exception.Message));
        }

        /// <summary>
        /// Tests that a task throwing a <see cref="BackgroundTaskFailureException"/> keeps exactly that instance as its exception, rather than being wrapped a second time.
        /// </summary>
        [Fact]
        public async Task BackgroundTask_RefusalException()
        {
            TestThrowingRefusalBackgroundTask task = new();

            task.Start();

            int timeoutMs = 1000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);
            Assert.Equal(BackgroundTaskStatus.Failed, task.BackgroundTaskStatus);

            BackgroundTaskFailureException? backgroundTaskFailureException = Assert.IsType<BackgroundTaskFailureException>(task.Exception);
            Assert.Equal("A user with the email user@digiproject.uk already exists - no user was created", backgroundTaskFailureException.Message);
        }

        /// <summary>
        /// Tests that a failed run leaves no failure behind after the same task succeeds on a restart, so a row never shows the reason of a run before the last one.
        /// </summary>
        [Fact]
        public async Task BackgroundTask_RestartClearsFailure()
        {
            TestConfigurableBackgroundTask task = new() { ShouldSucceed = false };

            task.Start();

            int timeoutMs = 1000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);
            Assert.NotNull(task.Exception);
            Assert.IsType<BackgroundTaskFailureException>(task.Exception);
            Assert.Equal(BackgroundTaskStatus.Failed, task.BackgroundTaskStatus);

            task.ShouldSucceed = true;

            task.Start();

            timeoutMs = 1000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);
            Assert.Null(task.Exception);
            Assert.True(task.IsSucceeded);
            Assert.Equal(BackgroundTaskStatus.Completed, task.BackgroundTaskStatus);
        }

        /// <summary>
        /// Tests that a run stopped by cancelling its task is not wrapped as a <see cref="BackgroundTaskFailureException"/>: it returned false only because its operator asked it to stop, and a stop is not a failure to report.
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_Cancellation_NoFailureException()
        {
            TestCancelableBackgroundTask task = new(delayMs: 2000);

            TaskCompletionSource<bool> taskCompletionSource = new();
            task.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            task.Start();

            // Allow task to run briefly, then stop it - the stop requests cancellation and returns while the drain continues (DiGi.Core#15)
            await Task.Delay(50);
            await task.StopAsync();

            await taskCompletionSource.Task.WaitAsync(System.TimeSpan.FromSeconds(5));

            Assert.Null(task.Exception);
        }

        /// <summary>
        /// Tests the cancelable lifecycle of a background task, verifying cancellation triggers and event firing.
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_Cancellation()
        {
            TestCancelableBackgroundTask task = new(delayMs: 2000);

            bool canceledFired = false;
            task.Canceled += (s, e) => canceledFired = true;

            TaskCompletionSource<bool> taskCompletionSource = new();
            task.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            task.Start();

            // Allow task to run briefly
            await Task.Delay(50);
            Assert.Equal(CancelableBackgroundTaskStatus.Running, task.CancelableBackgroundTaskStatus);

            // Stop the task (this requests cancellation and returns while the drain continues in the background)
            await task.StopAsync();

            await taskCompletionSource.Task.WaitAsync(System.TimeSpan.FromSeconds(5));

            // A stopped run reports Canceled until the next Start (DiGi.Core#9).
            Assert.False(task.IsRunning);
            Assert.Equal(CancelableBackgroundTaskStatus.Canceled, task.CancelableBackgroundTaskStatus);
            Assert.True(canceledFired);
        }

        /// <summary>
        /// Tests that an <see cref="OperationCanceledException"/> the task's own source did not request - a request timeout - is kept as the task's exception instead of being swallowed as a cancellation and replaced by the generic <see cref="BackgroundTaskFailureException"/>.
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_Timeout_KeepsException()
        {
            TestTimingOutBackgroundTask task = new();

            bool canceledFired = false;
            task.Canceled += (s, e) => canceledFired = true;

            task.Start();

            int timeoutMs = 1000;
            while ((task.IsRunning || !task.IsCompleted) && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            TaskCanceledException taskCanceledException = Assert.IsType<TaskCanceledException>(task.Exception);
            Assert.Equal("Request timed out after 20s", taskCanceledException.Message);
            Assert.False(task.IsSucceeded);
            Assert.Equal(CancelableBackgroundTaskStatus.Failed, task.CancelableBackgroundTaskStatus);
            Assert.False(canceledFired);
        }

        /// <summary>
        /// Tests that an <see cref="OperationCanceledException"/> thrown after the operator stopped the task is still a cancellation, even when it does not carry the task's token: the filter keys on the task's source, not on the exception.
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_TimeoutAfterStop_IsCancel()
        {
            TestTimingOutAfterStopBackgroundTask task = new();

            bool canceledFired = false;
            task.Canceled += (s, e) => canceledFired = true;

            TaskCompletionSource<bool> taskCompletionSource = new();
            task.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            task.Start();

            await Task.Delay(50);
            await task.StopAsync();

            await taskCompletionSource.Task.WaitAsync(System.TimeSpan.FromSeconds(5));

            Assert.Null(task.Exception);
            Assert.True(canceledFired);
        }

        /// <summary>
        /// Tests that StopAsync returns as soon as cancellation is requested, leaving the drain to finish in the background, and that the run is observable through IsCancelling until it reports Canceled (DiGi.Core#15).
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_Stop_ReturnsPromptly()
        {
            TestUnresponsiveBackgroundTask task = new(delayMs: 1000);

            TaskCompletionSource<bool> taskCompletionSource = new();
            task.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            task.Start();

            await Task.Delay(50);
            await task.StopAsync();

            // On the unmodified code StopAsync awaited the drain, so the run was already finished here (DiGi.Core#15).
            Assert.False(task.IsCompleted);
            Assert.True(task.IsCancelling);
            Assert.Equal(CancelableBackgroundTaskStatus.Cancelling, task.CancelableBackgroundTaskStatus);

            await taskCompletionSource.Task.WaitAsync(System.TimeSpan.FromSeconds(5));

            Assert.False(task.IsCancelling);
            Assert.False(task.IsRunning);
            Assert.Null(task.Exception);
            Assert.True(task.IsCanceled);
            Assert.Equal(CancelableBackgroundTaskStatus.Canceled, task.CancelableBackgroundTaskStatus);
        }

        /// <summary>
        /// Tests that a second stop requested while the first one drains is a no-op: Cancelling and Canceled each fire exactly once (DiGi.Core#15).
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_Stop_Twice_IsNoOp()
        {
            TestUnresponsiveBackgroundTask task = new(delayMs: 500);

            int cancellingCount = 0;
            int canceledCount = 0;
            task.Cancelling += (object? sender, EventArgs e) => Interlocked.Increment(ref cancellingCount);
            task.Canceled += (object? sender, EventArgs e) => Interlocked.Increment(ref canceledCount);

            TaskCompletionSource<bool> taskCompletionSource = new();
            task.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            task.Start();

            await Task.Delay(50);
            await task.StopAsync();
            await task.StopAsync();

            // Cancelling is raised synchronously inside the first stop, before the drain can end.
            Assert.Equal(1, cancellingCount);

            await taskCompletionSource.Task.WaitAsync(System.TimeSpan.FromSeconds(5));

            Assert.Equal(1, canceledCount);
            Assert.False(task.IsCancelling);
        }

        /// <summary>
        /// Tests that stopping a run that already finished on its own is cleanup only: no Canceled event, the status stays Completed and the next run starts normally (DiGi.Core#15).
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_Stop_AfterCompletion_IsNoCanceledEvent()
        {
            TestCancelableBackgroundTask task = new(delayMs: 20);

            int canceledCount = 0;
            task.Canceled += (object? sender, EventArgs e) => canceledCount++;

            task.Start();

            int timeoutMs = 5000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);

            task.Stop();

            Assert.Equal(0, canceledCount);
            Assert.Equal(CancelableBackgroundTaskStatus.Completed, task.CancelableBackgroundTaskStatus);

            task.Start();

            timeoutMs = 5000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);
            Assert.Equal(0, canceledCount);
            Assert.Equal(CancelableBackgroundTaskStatus.Completed, task.CancelableBackgroundTaskStatus);
        }

        /// <summary>
        /// Tests that a run stopped by the synchronous Stop reports the canceled status.
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_Stop_Canceled()
        {
            TestCancelableBackgroundTask task = new(delayMs: 2000);

            bool canceledFired = false;
            task.Canceled += (s, e) => canceledFired = true;

            TaskCompletionSource<bool> taskCompletionSource = new();
            task.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            task.Start();

            await Task.Delay(50);
            task.Stop();
            await taskCompletionSource.Task.WaitAsync(System.TimeSpan.FromSeconds(5));

            Assert.False(task.IsRunning);
            Assert.True(task.IsCanceled);
            Assert.Equal(CancelableBackgroundTaskStatus.Canceled, task.CancelableBackgroundTaskStatus);
            Assert.True(canceledFired);
        }

        /// <summary>
        /// Tests that starting a stopped task again clears the canceled state once the new run completes.
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_RestartClearsCanceled()
        {
            TaskCompletionSource<bool> taskCompletionSource = new();
            TestCancelableBackgroundTask task = new(delayMs: 200);
            task.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            task.Start();
            await Task.Delay(50);
            await task.StopAsync();
            await taskCompletionSource.Task.WaitAsync(System.TimeSpan.FromSeconds(5));

            Assert.True(task.IsCanceled);

            task.Start();

            Assert.False(task.IsCanceled);

            int timeoutMs = 2000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.True(task.IsCompleted);
            Assert.False(task.IsCanceled);
            Assert.Equal(CancelableBackgroundTaskStatus.Completed, task.CancelableBackgroundTaskStatus);
        }

        /// <summary>
        /// Tests that stopping a task started again after it completed reports the canceled status.
        /// </summary>
        [Fact]
        public async Task CancelableBackgroundTask_RestartAfterCompletion()
        {
            TaskCompletionSource<bool> taskCompletionSource = new();
            TestCancelableBackgroundTask task = new(delayMs: 50);
            task.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            task.Start();

            int timeoutMs = 2000;
            while (!task.IsCompleted && timeoutMs > 0)
            {
                await Task.Delay(10);
                timeoutMs -= 10;
            }

            Assert.Equal(CancelableBackgroundTaskStatus.Completed, task.CancelableBackgroundTaskStatus);

            task.Start();
            await task.StopAsync();
            await taskCompletionSource.Task.WaitAsync(System.TimeSpan.FromSeconds(5));

            Assert.False(task.IsRunning);
            Assert.True(task.IsCanceled);
            Assert.Null(task.Exception);
            Assert.Equal(CancelableBackgroundTaskStatus.Canceled, task.CancelableBackgroundTaskStatus);
        }
    }
}
