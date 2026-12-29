using DiGi.Core.Classes;
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.UI.WPF.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A task whose run ignores the token for a fixed period, so a stop leaves a drain of a known length to observe (DiGi-Organization/DiGi.UI.WPF#1).
        /// </summary>
        private sealed class TestDrainingBackgroundTask : CancelableBackgroundTask
        {
            private readonly int delayMs;

            public TestDrainingBackgroundTask(int delayMs)
            {
                this.delayMs = delayMs;
            }

            protected override async Task<bool> ExecuteAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();

                // Deliberately does not tie the delay to the token: the drain must outlive the stop request so the
                // wrapper's cancelling state can be asserted (DiGi-Organization/DiGi.UI.WPF#1).
                await Task.Delay(delayMs, CancellationToken.None);
                return true;
            }
        }

        /// <summary>
        /// Tests that the wrapper presents the drain of a stop: while it lasts the toggle reads "Stopping…" and is disabled and the status reads "Cancelling"; when it ends the row returns to "Start"/enabled with the final status (DiGi-Organization/DiGi.UI.WPF#1).
        /// <para>The wrapper is attached to the task before it starts and the stop is requested outside the toggle command, so the fact also covers a refresh raised with no WPF application in the host - the unmodified RefreshAll threw NullReferenceException from the Starting event, which is why the old fact wrapped only finished runs.</para>
        /// </summary>
        [Fact]
        public async Task VisualBackgroundTask_Cancelling_ReflectsDrain()
        {
            TestDrainingBackgroundTask backgroundTask = new(delayMs: 1000);

            DiGi.UI.WPF.Classes.VisualBackgroundTask visualBackgroundTask = new(backgroundTask, "Test task", "A task stopped mid-run");

            bool toggleTextChanged = false;
            visualBackgroundTask.PropertyChanged += (object? sender, PropertyChangedEventArgs e) =>
            {
                // Only the test thread raises this one: the run timer ticks ExecutionTimeSpanText alone.
                if (e.PropertyName == nameof(visualBackgroundTask.ToggleText))
                {
                    toggleTextChanged = true;
                }
            };

            backgroundTask.Start();
            await Task.Delay(50);

            Assert.Equal("Stop", visualBackgroundTask.ToggleText);
            Assert.True(visualBackgroundTask.CanToggle);

            TaskCompletionSource<bool> taskCompletionSource = new();
            backgroundTask.Canceled += (object? sender, EventArgs e) => taskCompletionSource.TrySetResult(true);

            await backgroundTask.StopAsync();

            // The wrapper reacted to the request-time Cancelling event, inline: no WPF application runs in a test host.
            Assert.True(toggleTextChanged, "the Cancelling event did not refresh the wrapper");
            Assert.Equal("Stopping…", visualBackgroundTask.ToggleText);
            Assert.False(visualBackgroundTask.CanToggle);
            Assert.Equal("Cancelling", visualBackgroundTask.Status);

            await taskCompletionSource.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal("Start", visualBackgroundTask.ToggleText);
            Assert.True(visualBackgroundTask.CanToggle);
            Assert.Equal("Canceled", visualBackgroundTask.Status);
            Assert.Null(visualBackgroundTask.ExceptionText);
        }
    }
}
