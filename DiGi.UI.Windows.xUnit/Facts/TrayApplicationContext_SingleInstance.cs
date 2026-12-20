using DiGi.UI.Windows.Classes;
using System;
using System.Globalization;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Windows.Threading;

namespace DiGi.UI.Windows.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the guard is off by default (<see cref="TrayApplicationContextOptions.SingleInstanceName"/> is null): no mutex is taken and no pipe is opened, so two contexts of the same user are both first instances and the behaviour is unchanged (D44).
        /// </summary>
        [Fact]
        public void TrayApplicationContext_SingleInstanceOffByDefault()
        {
            SingleInstanceRun singleInstanceRun_1 = ConstructSingleInstance(new TrayApplicationContextOptions(), keepAlive: false);
            SingleInstanceRun singleInstanceRun_2 = ConstructSingleInstance(new TrayApplicationContextOptions(), keepAlive: false);

            foreach (SingleInstanceRun singleInstanceRun in new[] { singleInstanceRun_1, singleInstanceRun_2 })
            {
                Assert.Null(singleInstanceRun.Exception);
                Assert.False(singleInstanceRun.IsSecondaryInstance);
                Assert.False(singleInstanceRun.IsBlockedByAnotherAccount);
                Assert.Null(singleInstanceRun.ShownMessage);
                Assert.False(singleInstanceRun.HasMutex);
                Assert.Null(singleInstanceRun.PipeName);
                Assert.False(singleInstanceRun.PipeListening);
                Assert.True(singleInstanceRun.HasIcon);
                Assert.True(singleInstanceRun.HasWindow);
            }
        }

        /// <summary>
        /// Verifies a first start with a name set: the constructor takes the mutex <c>Global\&lt;name&gt;-&lt;user SID&gt;</c> - no other thread can acquire it while the instance runs, which is what puts it before the icon - and opens the pipe <c>\\.\pipe\&lt;name&gt;-&lt;user SID&gt;</c>, without reporting anything (D44).
        /// </summary>
        [Fact]
        public void TrayApplicationContext_SingleInstanceFirstStart()
        {
            string name = "DiGi.UI.Windows.xUnit." + Guid.NewGuid().ToString("N");
            string sid = WindowsIdentity.GetCurrent().User!.Value;
            string mutexName = @"Global\" + name + "-" + sid;

            SingleInstanceRun singleInstanceRun = ConstructSingleInstance(new TrayApplicationContextOptions() { SingleInstanceName = name }, keepAlive: true);
            try
            {
                Assert.Null(singleInstanceRun.Exception);
                Assert.False(singleInstanceRun.IsSecondaryInstance);
                Assert.False(singleInstanceRun.IsBlockedByAnotherAccount);
                Assert.Null(singleInstanceRun.ShownMessage);
                Assert.True(singleInstanceRun.HasIcon);
                Assert.True(singleInstanceRun.HasWindow);
                Assert.True(singleInstanceRun.HasMutex);

                // The running instance's thread holds the mutex, so another thread cannot take it while it lives.
                Assert.True(Mutex.TryOpenExisting(mutexName, out Mutex? mutex_Owned));
                Assert.False(mutex_Owned!.WaitOne(TimeSpan.Zero));
                mutex_Owned.Dispose();

                Assert.Equal(name + "-" + sid, singleInstanceRun.PipeName);
                Assert.True(singleInstanceRun.PipeListening);
            }
            finally
            {
                singleInstanceRun.Stop();
            }
        }

        /// <summary>
        /// Verifies that an abandoned mutex counts as acquired: the holder's thread died without releasing it (a crashed tray, whose pipe died with its process), and the next start becomes the first instance instead of a second one (D44).
        /// </summary>
        [Fact]
        public void TrayApplicationContext_SingleInstanceAbandonedMutex()
        {
            string name = "DiGi.UI.Windows.xUnit." + Guid.NewGuid().ToString("N");
            string mutexName = @"Global\" + name + "-" + WindowsIdentity.GetCurrent().User!.Value;

            // The holder: it creates and owns the mutex, then its thread exits - the mutex is abandoned but stays
            // alive through this handle, as an object of a crashed process stays until its handles are gone.
            Mutex? mutex_Abandoned = null;
            Thread thread_Holder = new(() => { mutex_Abandoned = new Mutex(true, mutexName, out _); });
            thread_Holder.Start();
            thread_Holder.Join();

            SingleInstanceRun singleInstanceRun = ConstructSingleInstance(new TrayApplicationContextOptions() { SingleInstanceName = name }, keepAlive: false);
            try
            {
                Assert.Null(singleInstanceRun.Exception);
                Assert.False(singleInstanceRun.IsSecondaryInstance);
                Assert.False(singleInstanceRun.IsBlockedByAnotherAccount);
                Assert.Null(singleInstanceRun.ShownMessage);
                Assert.True(singleInstanceRun.HasMutex);
                Assert.True(singleInstanceRun.PipeListening);
                Assert.True(singleInstanceRun.HasIcon);
            }
            finally
            {
                singleInstanceRun.Stop();
                mutex_Abandoned?.Dispose();
            }
        }

        /// <summary>
        /// Verifies a second start in the same Windows session: it reports <see cref="TrayApplicationContext{TWindow}.IsSecondaryInstance"/> - the signal <c>App.OnStartup</c> shuts the process down on - creates no icon and no window, shows no message, and its <c>activate</c> reaches the running tray, whose window is shown on its dispatcher (D44).
        /// </summary>
        [Fact]
        public void TrayApplicationContext_SecondarySameSession()
        {
            string name = "DiGi.UI.Windows.xUnit." + Guid.NewGuid().ToString("N");

            // The running tray starts in the tray only, so its window becoming visible is the activation's doing.
            SingleInstanceRun running = ConstructSingleInstance(new TrayApplicationContextOptions() { SingleInstanceName = name, ShowWindowOnStartup = false }, keepAlive: true);
            try
            {
                Assert.Null(running.Exception);
                Assert.False(running.IsSecondaryInstance);
                Assert.False(running.Context!.IsWindowVisible);

                SingleInstanceRun second = ConstructSingleInstance(new TrayApplicationContextOptions() { SingleInstanceName = name }, keepAlive: false);

                Assert.Null(second.Exception);
                Assert.True(second.IsSecondaryInstance);
                Assert.Null(second.ShownMessage);
                Assert.False(second.HasIcon);
                Assert.False(second.HasWindow);

                Assert.True(SpinWait.SpinUntil(() => running.Context!.SingleInstanceActivateCount == 1, TimeSpan.FromSeconds(5)), "the running tray never received the activate message");
                Assert.True(SpinWait.SpinUntil(() => running.Context!.IsWindowVisible, TimeSpan.FromSeconds(5)), "the activate did not show the running tray's window");
            }
            finally
            {
                running.Stop();
            }
        }

        /// <summary>
        /// Verifies a second start while the running tray answers with another Windows session's id: it reports <see cref="TrayApplicationContext{TWindow}.IsSecondaryInstance"/> and shows <c>DiGi Node is already running in another Windows session</c> instead of activating a window, and creates no icon and no window itself (D44).
        /// </summary>
        [Fact]
        public void TrayApplicationContext_SecondaryOtherSession()
        {
            string name = "DiGi.UI.Windows.xUnit." + Guid.NewGuid().ToString("N");
            string sid = WindowsIdentity.GetCurrent().User!.Value;
            string mutexName = @"Global\" + name + "-" + sid;
            string pipeName = name + "-" + sid;

            // The running tray: this thread owns the mutex, so the constructing thread finds it taken, and the
            // pipe answers with a session id that is not the constructing thread's.
            Mutex mutex_Running = new(true, mutexName, out _);
            using NamedPipeServerStream namedPipeServerStream_Fake = new(pipeName, PipeDirection.InOut, 1);
            Thread thread_Fake = new(() =>
            {
                try
                {
                    namedPipeServerStream_Fake.WaitForConnection();
                    byte[] buffer = new byte[64];
                    _ = namedPipeServerStream_Fake.Read(buffer, 0, buffer.Length);

                    byte[] reply = System.Text.Encoding.UTF8.GetBytes((System.Diagnostics.Process.GetCurrentProcess().SessionId + 1).ToString(CultureInfo.InvariantCulture));
                    namedPipeServerStream_Fake.Write(reply, 0, reply.Length);
                }
                catch (Exception)
                {
                    // The second start gave up or the test ended: nothing to report.
                }
            });
            thread_Fake.Start();

            SingleInstanceRun singleInstanceRun = ConstructSingleInstance(new TrayApplicationContextOptions() { SingleInstanceName = name }, keepAlive: false);
            thread_Fake.Join(10000);

            Assert.Null(singleInstanceRun.Exception);
            Assert.True(singleInstanceRun.IsSecondaryInstance);
            Assert.Equal("DiGi Node is already running in another Windows session", singleInstanceRun.ShownMessage);
            Assert.False(singleInstanceRun.HasIcon);
            Assert.False(singleInstanceRun.HasWindow);

            mutex_Running.Dispose();
        }

        /// <summary>
        /// Verifies a start an existing single-instance object refuses: the guard cannot take the pipe (FirstPipeInstance), so it starts nothing - no icon, no window, no held mutex - and reports <c>Another Windows account blocks DiGi Node</c>. A test cannot create an object owned by another Windows account, so it pre-creates the pipe, which produces the same refusal the guard makes for a foreign object (DiGi.Node 07 T22).
        /// </summary>
        [Fact]
        public void TrayApplicationContext_BlockedByExistingObject()
        {
            string name = "DiGi.UI.Windows.xUnit." + Guid.NewGuid().ToString("N");
            string pipeName = name + "-" + WindowsIdentity.GetCurrent().User!.Value;

            using NamedPipeServerStream namedPipeServerStream_Existing = new(pipeName, PipeDirection.InOut, 1);

            SingleInstanceRun singleInstanceRun = ConstructSingleInstance(new TrayApplicationContextOptions() { SingleInstanceName = name }, keepAlive: false);

            Assert.Null(singleInstanceRun.Exception);
            Assert.True(singleInstanceRun.IsBlockedByAnotherAccount);
            Assert.False(singleInstanceRun.IsSecondaryInstance);
            Assert.Equal("Another Windows account blocks DiGi Node", singleInstanceRun.ShownMessage);
            Assert.False(singleInstanceRun.HasIcon);
            Assert.False(singleInstanceRun.HasWindow);
            Assert.False(singleInstanceRun.PipeListening);
            Assert.False(singleInstanceRun.HasMutex);
        }

        /// <summary>
        /// Verifies the activation pipe is created with <c>PIPE_REJECT_REMOTE_CLIENTS</c>: a remote connection cannot be made from one machine, so the fact asserts the flag the Win32 docs reserve for it was passed to <c>CreateNamedPipe</c> - which the probes behind this guard verified sets it - alongside the current-user-only security descriptor (DiGi.Node 07 T22).
        /// </summary>
        [Fact]
        public void TrayApplicationContext_RejectsRemoteClients()
        {
            string name = "DiGi.UI.Windows.xUnit." + Guid.NewGuid().ToString("N");

            SingleInstanceRun singleInstanceRun = ConstructSingleInstance(new TrayApplicationContextOptions() { SingleInstanceName = name }, keepAlive: false);
            try
            {
                Assert.Null(singleInstanceRun.Exception);
                Assert.True(singleInstanceRun.PipeListening);
                Assert.Equal(Imports.PipeRejectRemoteClients, singleInstanceRun.PipeMode);
                Assert.True(singleInstanceRun.HasIcon);
            }
            finally
            {
                singleInstanceRun.Stop();
            }
        }

        private sealed class SingleInstanceRun
        {
            public Exception? Exception { get; set; }

            public TestTrayApplicationContext? Context { get; set; }

            public bool IsSecondaryInstance { get; set; }

            public bool IsBlockedByAnotherAccount { get; set; }

            public string? ShownMessage { get; set; }

            public bool HasIcon { get; set; }

            public bool HasWindow { get; set; }

            public bool HasMutex { get; set; }

            public string? PipeName { get; set; }

            public bool PipeListening { get; set; }

            public int PipeMode { get; set; }

            /// <summary>
            /// Gets or sets the STA thread that constructed the context; <see cref="Stop"/> joins it.
            /// </summary>
            public Thread? Thread { get; set; }

            /// <summary>
            /// Gets or sets the event that ends the dispatcher pump of a run that was kept alive.
            /// </summary>
            public ManualResetEventSlim? Release { get; set; }

            /// <summary>
            /// Ends a run that was kept alive: stops the dispatcher pump and releases the tray of its STA thread.
            /// </summary>
            public void Stop()
            {
                Release?.Set();
                Thread?.Join(10000);
            }
        }

        /// <summary>
        /// Constructs the context on an STA thread, as the tray application does. With <paramref name="keepAlive"/> the thread keeps the dispatcher pumping until <see cref="SingleInstanceRun.Stop"/>, so a fact can talk to a running first instance; without it the context is released as soon as its state has been read.
        /// <para>The guard lives for the lifetime of the process: a first instance keeps its mutex and its pipe listener until the test process ends, which the per-fact names keep independent of each other.</para>
        /// </summary>
        /// <param name="trayApplicationContextOptions">The switches the context is constructed with.</param>
        /// <param name="keepAlive">Whether the STA thread keeps pumping after the constructor returned.</param>
        /// <returns>The state the constructor produced.</returns>
        private static SingleInstanceRun ConstructSingleInstance(TrayApplicationContextOptions trayApplicationContextOptions, bool keepAlive)
        {
            SingleInstanceRun singleInstanceRun = new();
            ManualResetEventSlim manualResetEventSlim_Constructed = new(false);
            ManualResetEventSlim manualResetEventSlim_Release = new(false);
            singleInstanceRun.Release = manualResetEventSlim_Release;

            Thread thread = new(() =>
            {
                try
                {
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                    TestTrayApplicationContext testTrayApplicationContext = new(trayApplicationContextOptions);
                    singleInstanceRun.Context = testTrayApplicationContext;
                    singleInstanceRun.IsSecondaryInstance = testTrayApplicationContext.IsSecondaryInstance;
                    singleInstanceRun.IsBlockedByAnotherAccount = testTrayApplicationContext.IsBlockedByAnotherAccount;
                    singleInstanceRun.ShownMessage = testTrayApplicationContext.ShownMessage;
                    singleInstanceRun.HasIcon = testTrayApplicationContext.HasIcon;
                    singleInstanceRun.HasWindow = testTrayApplicationContext.HasWindow;
                    singleInstanceRun.HasMutex = testTrayApplicationContext.SingleInstanceMutex is not null;
                    singleInstanceRun.PipeName = testTrayApplicationContext.SingleInstancePipeName;
                    singleInstanceRun.PipeListening = testTrayApplicationContext.SingleInstancePipeListening;
                    singleInstanceRun.PipeMode = testTrayApplicationContext.SingleInstancePipeMode;
                }
                catch (Exception exception)
                {
                    singleInstanceRun.Exception = exception;
                }
                finally
                {
                    manualResetEventSlim_Constructed.Set();
                }

                if (keepAlive && singleInstanceRun.Exception is null)
                {
                    DispatcherFrame dispatcherFrame = new();
                    DispatcherTimer dispatcherTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
                    dispatcherTimer.Tick += (object? sender, EventArgs e) =>
                    {
                        if (manualResetEventSlim_Release.IsSet)
                        {
                            dispatcherTimer.Stop();
                            dispatcherFrame.Continue = false;
                        }
                    };
                    dispatcherTimer.Start();

                    Dispatcher.PushFrame(dispatcherFrame);
                }

                try
                {
                    singleInstanceRun.Context?.Release();
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });

            thread.SetApartmentState(ApartmentState.STA);
            singleInstanceRun.Thread = thread;
            thread.Start();

            manualResetEventSlim_Constructed.Wait(10000);

            return singleInstanceRun;
        }
    }
}
