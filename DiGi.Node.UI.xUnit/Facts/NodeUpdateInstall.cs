using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// An update installs without a click only when it waits for the jobs, or when the setting is on and nothing at all is disturbed; never while a job, a measurement, a pairing or a question is open.
        /// </summary>
        [Theory]
        [InlineData("0.1.4", true, false, false, null, true, true, true)]
        [InlineData("0.1.4", true, false, false, "0.1.4", false, false, true)]
        [InlineData("0.1.4", true, true, true, null, false, false, false)]
        [InlineData(null, true, false, true, null, false, false, false)]
        [InlineData("0.1.4", false, false, false, null, false, false, false)]
        [InlineData("0.1.4", false, false, true, null, false, false, true)]
        [InlineData("0.1.4", false, false, true, "0.1.3", false, false, true)]
        [InlineData("0.1.4", false, true, true, null, false, false, false)]
        [InlineData("0.1.4", false, false, true, null, true, false, false)]
        [InlineData("0.1.4", false, false, true, null, false, true, false)]
        [InlineData("0.1.4", false, false, true, "0.1.4", false, false, false)]
        public void NodeUpdateInstall_IsUpdateDue(string? version_Ready, bool isWaiting, bool isOccupied, bool updateWhenIdle, string? version_Tried, bool isWindowOpen, bool isResultWaiting, bool expected)
        {
            Assert.Equal(expected, Query.IsUpdateDue(version_Ready, isWaiting, isOccupied, updateWhenIdle, version_Tried, isWindowOpen, isResultWaiting));
        }

        /// <summary>
        /// An announced minimum version is said before its moment only, on the day the user reads, and only to a version below it.
        /// </summary>
        [Fact]
        public void NodeUpdateInstall_AnnouncementText()
        {
            DateTimeOffset now = new(2027, 1, 10, 12, 0, 0, TimeSpan.FromHours(1));
            DateTimeOffset nextAt = new(2027, 1, 13, 23, 30, 0, TimeSpan.Zero);

            Assert.Equal("Update before 14 January, or this machine gets no more jobs.", Query.UpdateAnnouncementText("0.1.3", "0.1.4", nextAt, now));
            Assert.Null(Query.UpdateAnnouncementText("0.1.4", "0.1.4", nextAt, now));
            Assert.Null(Query.UpdateAnnouncementText("0.1.3", "0.1.4", nextAt, nextAt));
            Assert.Null(Query.UpdateAnnouncementText("0.1.3", "0.1.4", null, now));
            Assert.Null(Query.UpdateAnnouncementText("0.1.3", null, nextAt, now));
        }

        /// <summary>
        /// The banner in each state: nothing, ready, announced, required, waiting for the jobs and installing, laid out off screen, with the texts, the buttons and the colour of the tray.
        /// </summary>
        [Fact]
        public void NodeUpdateInstall_Banner()
        {
            RunSta(() =>
            {
                MainWindow mainWindow = new();
                double width = mainWindow.Width - FrameWidth;
                const double height = 480 - FrameHeight;
                int updates = 0;
                int ends = 0;
                mainWindow.UpdateRequested += (s, e) => updates++;
                mainWindow.UpdateWaitEndRequested += (s, e) => ends++;

                mainWindow.SetData(new NodeSettingOptions(), null, true);
                mainWindow.SetVersion("0.1.3");
                mainWindow.SetSessionState(NodeSessionState.Connected);
                mainWindow.SetHeartbeat(true, false, null, null, NodeBusyReason.Undefined);
                Border border = Named<Border>(mainWindow, "Border_Update");
                TextBlock textBlock = Named<TextBlock>(mainWindow, "TextBlock_Update");
                Button button = Named<Button>(mainWindow, "Button_Update");
                Button button_Stop = Named<Button>(mainWindow, "Button_UpdateStopWaiting");
                Assert.Equal(Visibility.Collapsed, border.Visibility);
                Assert.Equal(Visibility.Collapsed, Named<TextBlock>(mainWindow, "TextBlock_UpdateAnnouncement").Visibility);
                Assert.Equal(NodeTrayState.Available, mainWindow.TrayState);

                mainWindow.SetNextMinimumVersion("0.1.4", DateTimeOffset.Now.AddDays(5));
                Assert.Equal(Visibility.Visible, border.Visibility);
                Assert.Equal(Visibility.Collapsed, Named<WrapPanel>(mainWindow, "WrapPanel_Update").Visibility);
                Assert.Equal(NodeTrayState.Available, mainWindow.TrayState);
                AssertLaidOut(mainWindow, width, height, "TextBlock_UpdateAnnouncement");

                mainWindow.SetUpdate("0.1.4", false, false);
                Assert.Equal("Update 0.1.4 is available", textBlock.Text);
                Assert.Equal(NodeTrayState.UpdateAvailable, mainWindow.TrayState);
                Assert.Equal("Update 0.1.4 available", mainWindow.StateText);
                Assert.Equal(Visibility.Collapsed, button_Stop.Visibility);
                AssertLaidOut(mainWindow, width, height, "TextBlock_Update", "TextBlock_UpdateAnnouncement", "Button_Update", "Button_Remove");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(1, updates);

                mainWindow.SetUpdate("0.1.4", true, false);
                AssertLaidOut(mainWindow, width, height, "TextBlock_Update", "Button_Update", "Button_UpdateStopWaiting", "Button_Remove");
                button_Stop.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(1, ends);

                // After a restart the update is not looked up yet, but the wait can be ended.
                mainWindow.SetUpdate(null, true, false);
                Assert.Equal(Visibility.Collapsed, button.Visibility);
                AssertLaidOut(mainWindow, width, height, "TextBlock_Update", "Button_UpdateStopWaiting");

                mainWindow.SetUpdate("0.1.4", false, true);
                Assert.StartsWith("Updating to 0.1.4", textBlock.Text, StringComparison.Ordinal);
                Assert.Equal(Visibility.Collapsed, Named<WrapPanel>(mainWindow, "WrapPanel_Update").Visibility);

                mainWindow.SetSessionState(NodeSessionState.UpdateRequired);
                mainWindow.SetUpdate("0.1.4", false, false);
                Assert.Equal("Update required: 0.1.4 is ready.", textBlock.Text);
                Assert.Equal(Visibility.Collapsed, Named<TextBlock>(mainWindow, "TextBlock_UpdateAnnouncement").Visibility);
                AssertLaidOut(mainWindow, width, height, "TextBlock_Update", "Button_Update", "Button_Remove");

                mainWindow.Close();
                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// The question while a job runs: each button gives its answer, and Not now or closing the window gives none.
        /// </summary>
        [Fact]
        public void NodeUpdateInstall_Question()
        {
            RunSta(() =>
            {
                foreach ((string name, NodeUpdateChoice nodeUpdateChoice) in new[] { ("Button_CancelJob", NodeUpdateChoice.Cancel), ("Button_WhenFinished", NodeUpdateChoice.WhenFinished) })
                {
                    UpdateWindow updateWindow = new("0.1.4");
                    AssertLaidOut(updateWindow, updateWindow.Width - FrameWidth, 220, "TextBlock_Question", "Button_CancelJob", "Button_WhenFinished", "Button_NotNow");
                    Assert.Contains("0.1.4", Named<TextBlock>(updateWindow, "TextBlock_Question").Text, StringComparison.Ordinal);
                    Assert.Equal(NodeUpdateChoice.Undefined, updateWindow.NodeUpdateChoice);
                    Assert.True(Named<Button>(updateWindow, "Button_NotNow").IsCancel);

                    Named<Button>(updateWindow, name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(nodeUpdateChoice, updateWindow.NodeUpdateChoice);
                }

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// While an update waits the running job goes on to its end, nothing else is claimed and the machine says it updates; when the wait ends it claims again.
        /// </summary>
        [MediumFact]
        public async Task NodeUpdateInstall_WaitingClaimsNothingNew()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            List<FakeNodeWorker> fakeNodeWorkers = await nodeJobHarness.RunJobsAsync(fakeNodeJob);

            nodeJobHarness.Manager.IsDraining = true;
            int count = nodeJobHarness.Server.Of("claim").Count;
            FakeNodeJob fakeNodeJob_Next = nodeJobHarness.Server.Offer();
            nodeJobHarness.Manager.Accept(HeartbeatResult(jobAvailable: true), null);
            await nodeJobHarness.AdvanceAsync(3);

            Assert.True(nodeJobHarness.Manager.IsRunning);
            Assert.False(fakeNodeWorkers[0].IsKilled);
            Assert.Equal((NodeState.Updating, NodeBusyReason.Undefined), nodeJobHarness.Manager.Activity(NodeState.Idle, NodeBusyReason.Undefined));

            fakeNodeWorkers[0].Complete();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded && !nodeJobHarness.Manager.IsRunning);
            await nodeJobHarness.AdvanceAsync(3);

            Assert.Equal(count, nodeJobHarness.Server.Of("claim").Count);
            Assert.Equal(NodeJobStatus.Queued, fakeNodeJob_Next.Status);
            Assert.False(nodeJobHarness.Manager.IsResultWaiting);

            nodeJobHarness.Manager.IsDraining = false;
            nodeJobHarness.Manager.Accept(HeartbeatResult(jobAvailable: true), null);
            await nodeJobHarness.UntilAsync(() => nodeJobHarness.Host.Worker(fakeNodeJob_Next.Id) is not null);
        }

        /// <summary>
        /// A version below the minimum finishes its running job and claims no other, although the server says one waits.
        /// </summary>
        [MediumFact]
        public async Task NodeUpdateInstall_BelowTheMinimumFinishesItsJob()
        {
            await using NodeJobHarness nodeJobHarness = new();
            FakeNodeJob fakeNodeJob = nodeJobHarness.Server.Offer();
            List<FakeNodeWorker> fakeNodeWorkers = await nodeJobHarness.RunJobsAsync(fakeNodeJob);

            int count = nodeJobHarness.Server.Of("claim").Count;
            FakeNodeJob fakeNodeJob_Next = nodeJobHarness.Server.Offer();
            nodeJobHarness.Manager.Accept(HeartbeatResult(code: "NodeOutdated", minimumVersion: "0.2.0", jobAvailable: true), null);
            Assert.True(nodeJobHarness.Manager.IsRunning);
            Assert.False(fakeNodeWorkers[0].IsKilled);

            fakeNodeWorkers[0].Complete();
            await nodeJobHarness.UntilAsync(() => fakeNodeJob.Status == NodeJobStatus.Succeeded);
            Assert.Equal(count, nodeJobHarness.Server.Of("claim").Count);
            Assert.Equal(NodeJobStatus.Queued, fakeNodeJob_Next.Status);
        }

        /// <summary>
        /// Before the installation the next heartbeat says that the machine updates, and the wait ends with its answer; without a server it ends with its time.
        /// </summary>
        [Fact]
        public async Task NodeUpdateInstall_TellsTheServer()
        {
            await using HeartbeatHarness heartbeatHarness = new();
            heartbeatHarness.Start();
            await heartbeatHarness.HeartbeatAsync();

            Task<bool> task = heartbeatHarness.Loop.TellUpdatingAsync(TimeSpan.FromMinutes(1));
            HeartbeatCall heartbeatCall = await heartbeatHarness.HeartbeatAsync();
            Assert.Equal(NodeState.Updating, heartbeatCall.Request.State);
            Assert.False(task.IsCompleted);

            heartbeatHarness.AnswerHeld(heartbeatCall, HeartbeatResult());
            Assert.True(await task.WaitAsync(HeartbeatStepTimeout));

            await using HeartbeatHarness heartbeatHarness_Silent = new();
            Assert.False(await heartbeatHarness_Silent.Loop.TellUpdatingAsync(TimeSpan.Zero));
        }

        /// <summary>
        /// The installation starts Velopack's program with the checked package, this process to wait for and the arguments of the next start, and nothing is looked up afterwards.
        /// </summary>
        [MediumFact]
        public async Task NodeUpdateInstall_StartsTheInstallation()
        {
            using UpdatePlace updatePlace = new();
            updatePlace.Offer("0.1.1");
            updatePlace.Rebuild([]);
            using NodeUpdater nodeUpdater = updatePlace.Updater();

            Assert.False(await nodeUpdater.VerifyAsync());
            Assert.True(await nodeUpdater.CheckAsync());
            Assert.True(await nodeUpdater.VerifyAsync());
            Assert.Equal(("0.1.0", "0.1.1", false), (nodeUpdater.InstalledVersion, nodeUpdater.ReadyVersion, nodeUpdater.IsUpToDate));

            // The download replaced the program with the one of the package.
            string path = Path.Combine(updatePlace.DirectoryPath, "started.txt");
            File.WriteAllText(updatePlace.UpdateExePath, "@echo %* > \"%~dp0started.tmp\"\r\n@move /y \"%~dp0started.tmp\" \"%~dp0started.txt\" > nul");
            Assert.True(await nodeUpdater.InstallAsync(true, ["--next"]));

            for (int i = 0; i < 500 && !File.Exists(path); i++)
            {
                await Task.Delay(20);
            }

            string text = File.ReadAllText(path);
            Assert.StartsWith("--silent apply ", text, StringComparison.Ordinal);
            Assert.Contains("DiGi.Node-0.1.1-stable-full.nupkg", text, StringComparison.Ordinal);
            Assert.Contains("--waitPid " + System.Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), text, StringComparison.Ordinal);
            Assert.DoesNotContain("--norestart", text, StringComparison.Ordinal);
            Assert.EndsWith("-- --next", text.TrimEnd(), StringComparison.Ordinal);

            updatePlace.Routes.Clear();
            Assert.True(await nodeUpdater.CheckAsync());
            Assert.Empty(updatePlace.Routes);
        }

        /// <summary>
        /// A package that changed after its download is not installed: it is no longer offered, and the next look loads the right one.
        /// </summary>
        [Fact]
        public async Task NodeUpdateInstall_ChangedPackageIsRefused()
        {
            using UpdatePlace updatePlace = new();
            updatePlace.Offer("0.1.1");
            using NodeUpdater nodeUpdater = updatePlace.Updater();
            Assert.True(await nodeUpdater.CheckAsync());

            int changes = 0;
            nodeUpdater.Changed += (_, _) => changes++;
            File.WriteAllBytes(Path.Combine(updatePlace.PackagesPath, "DiGi.Node-0.1.1-stable-full.nupkg"), UpdatePlace.Package("0.1.1", ("lib/app/a.dll", "another library")));

            Assert.False(await nodeUpdater.InstallAsync(false, []));
            Assert.Equal((null, 1), (nodeUpdater.ReadyVersion, changes));

            Assert.True(await nodeUpdater.CheckAsync());
            Assert.Equal("0.1.1", nodeUpdater.ReadyVersion);
            Assert.True(await nodeUpdater.VerifyAsync());
        }

        /// <summary>
        /// A look that finds nothing newer says so: a machine that waits for an update taken back works again.
        /// </summary>
        [Fact]
        public async Task NodeUpdateInstall_NothingNewer()
        {
            using UpdatePlace updatePlace = new();
            using NodeUpdater nodeUpdater = updatePlace.Updater();
            Assert.False(nodeUpdater.IsUpToDate);
            Assert.True(await nodeUpdater.CheckAsync());
            Assert.True(nodeUpdater.IsUpToDate);
        }

        /// <summary>
        /// What was chosen for an update survives a restart of the tray.
        /// </summary>
        [Fact]
        public void NodeUpdateInstall_StateFile()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string path = Path.Combine(directoryPath, "state.json");
                Assert.True(DiGi.Node.UI.Modify.Write(new NodeTrayData(true, "a@example.test", "0.1.4", "0.1.3"), path));

                foreach (NodeTrayData nodeTrayData in new[] { DiGi.Node.UI.Create.NodeTrayData(path), new NodeTrayData(DiGi.Node.UI.Create.NodeTrayData(path)) })
                {
                    Assert.True(nodeTrayData.IsBudgetNoticeClosed);
                    Assert.Equal("a@example.test", nodeTrayData.ProblemReportAddress);
                    Assert.Equal("0.1.4", nodeTrayData.WaitingUpdateVersion);
                    Assert.Equal("0.1.3", nodeTrayData.TriedUpdateVersion);
                }
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }
}
