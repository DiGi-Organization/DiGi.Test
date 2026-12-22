using DiGi.Node.UI.Classes;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Of two holders only one has the turn; the other waits, which the holder sees, and takes it after the release.
        /// </summary>
        [Fact]
        public async Task WindowsNodeRunTurn_OneHolderAtATime()
        {
            (string mutexName, string eventName) = RunTurnNames();
            using WindowsNodeRunTurn windowsNodeRunTurn = new(mutexName, eventName);
            using WindowsNodeRunTurn windowsNodeRunTurn_Other = new(mutexName, eventName);

            Assert.False(windowsNodeRunTurn.IsHeld);
            Assert.True(windowsNodeRunTurn.TryTake());
            Assert.True(windowsNodeRunTurn.TryTake());
            Assert.False(windowsNodeRunTurn.IsRequested);

            Assert.False(windowsNodeRunTurn_Other.TryTake());
            Assert.False(windowsNodeRunTurn_Other.IsHeld);
            Assert.False(windowsNodeRunTurn_Other.IsRequested);
            Assert.True(windowsNodeRunTurn.IsRequested);

            windowsNodeRunTurn.Release();
            Assert.False(windowsNodeRunTurn.IsHeld);
            await UntilAsync(() => windowsNodeRunTurn_Other.IsHeld, 3);
            Assert.False(windowsNodeRunTurn_Other.IsRequested);

            // And back again.
            Assert.False(windowsNodeRunTurn.TryTake());
            Assert.True(windowsNodeRunTurn_Other.IsRequested);
            windowsNodeRunTurn_Other.Release();
            await UntilAsync(() => windowsNodeRunTurn.IsHeld, 3);
        }

        /// <summary>
        /// A release by a holder that only waits ends the request: the holder of the turn sees no one and the turn is not taken later.
        /// </summary>
        [Fact]
        public void WindowsNodeRunTurn_WaitingEndsWithRelease()
        {
            (string mutexName, string eventName) = RunTurnNames();
            using WindowsNodeRunTurn windowsNodeRunTurn = new(mutexName, eventName);
            using WindowsNodeRunTurn windowsNodeRunTurn_Other = new(mutexName, eventName);

            Assert.True(windowsNodeRunTurn.TryTake());
            Assert.False(windowsNodeRunTurn_Other.TryTake());

            windowsNodeRunTurn_Other.Release();
            Assert.False(windowsNodeRunTurn.IsRequested);

            windowsNodeRunTurn.Release();
            Assert.False(windowsNodeRunTurn_Other.IsHeld);
            Assert.True(windowsNodeRunTurn.TryTake());
        }

        /// <summary>
        /// A holder that was disposed gives the turn up.
        /// </summary>
        [Fact]
        public async Task WindowsNodeRunTurn_DisposeGivesTheTurnUp()
        {
            (string mutexName, string eventName) = RunTurnNames();
            WindowsNodeRunTurn windowsNodeRunTurn = new(mutexName, eventName);
            using WindowsNodeRunTurn windowsNodeRunTurn_Other = new(mutexName, eventName);

            Assert.True(windowsNodeRunTurn.TryTake());
            Assert.False(windowsNodeRunTurn_Other.TryTake());

            windowsNodeRunTurn.Dispose();
            await UntilAsync(() => windowsNodeRunTurn_Other.IsHeld, 3);
            Assert.False(windowsNodeRunTurn.IsHeld);
            Assert.False(windowsNodeRunTurn.TryTake());
        }

        /// <summary>
        /// A turn left by a profile that ended without releasing it (an abandoned mutex) is taken, at once and also by one that waits.
        /// </summary>
        [Fact]
        public async Task WindowsNodeRunTurn_AbandonedTurnIsTaken()
        {
            foreach (bool isWaiting in new[] { false, true })
            {
                (string mutexName, string eventName) = RunTurnNames();

                // A mutex of its own, so that the handle outlives the thread that takes it and ends.
                using Mutex mutex = new(false, mutexName);
                using ManualResetEventSlim manualResetEventSlim_Taken = new(false);
                using ManualResetEventSlim manualResetEventSlim_End = new(false);
                Thread thread = new(() =>
                {
                    mutex.WaitOne();
                    manualResetEventSlim_Taken.Set();
                    manualResetEventSlim_End.Wait(TimeSpan.FromSeconds(10));
                });
                thread.Start();
                Assert.True(manualResetEventSlim_Taken.Wait(TimeSpan.FromSeconds(5)));

                using WindowsNodeRunTurn windowsNodeRunTurn = new(mutexName, eventName);
                if (isWaiting)
                {
                    Assert.False(windowsNodeRunTurn.TryTake());
                }

                manualResetEventSlim_End.Set();
                Assert.True(thread.Join(TimeSpan.FromSeconds(5)));

                if (isWaiting)
                {
                    await UntilAsync(() => windowsNodeRunTurn.IsHeld, 3);
                }
                else
                {
                    Assert.True(windowsNodeRunTurn.TryTake());
                }

                Assert.False(windowsNodeRunTurn.IsRequested);
            }
        }

        // Scratch names: never the names a tray of this computer uses.
        private static (string MutexName, string EventName) RunTurnNames()
        {
            string name = "DiGi.Node.UI.xUnit-" + Guid.NewGuid().ToString("N");
            return (name + "-Run", name + "-Waiting");
        }
    }
}