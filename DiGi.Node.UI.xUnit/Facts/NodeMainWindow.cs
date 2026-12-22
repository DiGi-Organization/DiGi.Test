using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what the window shows for what the heartbeat and the machine report: busy, a Windows that is too old, a required update, a lost connection and the budget notice.
        /// </summary>
        [Fact]
        public void NodeMainWindow_ShowsWhatTheHeartbeatSays()
        {
            ExceptionDispatchInfo? exceptionDispatchInfo = null;
            Thread thread = new(() =>
            {
                try
                {
                    MainWindow mainWindow = new();
                    mainWindow.SetData(new NodeSettingOptions(), null, true);
                    mainWindow.SetSessionState(NodeSessionState.Connected);
                    mainWindow.SetSpecification(new FakeNodeMachine().Specification());
                    mainWindow.SetHeartbeat(true, false, null, null, NodeBusyReason.Undefined);

                    Assert.Equal(NodeTrayState.Available, mainWindow.TrayState);
                    Assert.Null(Shown(mainWindow, "TextBlock_WindowsTooOld"));
                    Assert.Equal("DiGi Node may use up to 24 of 32 threads, 38 GB of memory and 50 GB of disk.", ((TextBlock)mainWindow.FindName("TextBlock_Budget")).Text);

                    mainWindow.SetHeartbeat(true, false, null, 26200, NodeBusyReason.OnBattery);
                    Assert.Equal(NodeTrayState.WindowsTooOld, mainWindow.TrayState);
                    Assert.Equal("Windows too old", mainWindow.StateText);
                    Assert.Contains("26200", Shown(mainWindow, "TextBlock_WindowsTooOld"));

                    mainWindow.SetHeartbeat(true, false, null, 26100, NodeBusyReason.OnBattery);
                    Assert.Equal(NodeTrayState.Busy, mainWindow.TrayState);
                    Assert.Equal("Busy: on battery", mainWindow.StateText);
                    Assert.Null(Shown(mainWindow, "TextBlock_WindowsTooOld"));

                    mainWindow.SetHeartbeat(true, true, "9.9.9", null, NodeBusyReason.Undefined);
                    Assert.Equal(NodeTrayState.UpdateAvailable, mainWindow.TrayState);
                    Assert.Contains("9.9.9", Shown(mainWindow, "TextBlock_Connection"));

                    mainWindow.SetHeartbeat(false, false, null, null, NodeBusyReason.Undefined);
                    Assert.Equal(NodeTrayState.Disconnected, mainWindow.TrayState);
                    Assert.Contains("Cannot reach DiGi", Shown(mainWindow, "TextBlock_Connection"));

                    // A new pairing forgets what the earlier connection said.
                    mainWindow.SetData(new NodeSettingOptions(), null, true);
                    Assert.Null(Shown(mainWindow, "TextBlock_Connection"));
                    Assert.Null(Shown(mainWindow, "TextBlock_WindowsTooOld"));

                    mainWindow.SetBudgetNoticeClosed(true);
                    Assert.Equal(Visibility.Collapsed, ((FrameworkElement)mainWindow.FindName("Border_Budget")).Visibility);
                }
                catch (Exception exception)
                {
                    exceptionDispatchInfo = ExceptionDispatchInfo.Capture(exception);
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            exceptionDispatchInfo?.Throw();

            // The text of a block that is shown, or null when it is collapsed.
            static string? Shown(MainWindow mainWindow, string name)
            {
                TextBlock textBlock = (TextBlock)mainWindow.FindName(name);
                return textBlock.Visibility == Visibility.Visible ? textBlock.Text : null;
            }
        }
    }
}
