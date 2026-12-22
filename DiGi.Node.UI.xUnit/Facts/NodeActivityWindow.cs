using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The Activity list while the events are not read, being read and read: the progress bar shows during a read, the list is newest first and names its rows.
        /// </summary>
        [Fact]
        public void NodeActivityWindow_NotReadPendingAndCompleted()
        {
            RunSta(async () =>
            {
                MainWindow mainWindow = new();
                Assert.Equal(Visibility.Collapsed, Named<GroupBox>(mainWindow, "GroupBox_Activity").Visibility);

                mainWindow.SetData(new NodeSettingOptions(), null, true);
                Assert.Equal(Visibility.Visible, Named<GroupBox>(mainWindow, "GroupBox_Activity").Visibility);
                Assert.Equal("Not read yet.", ShownText(mainWindow, "TextBlock_ActivityStatus"));

                await mainWindow.LoadNodeEventsAsync(null);
                Assert.Equal("Not read yet.", ShownText(mainWindow, "TextBlock_ActivityStatus"));
                Assert.Equal(Visibility.Collapsed, Named<StackPanel>(mainWindow, "StackPanel_Loading").Visibility);

                TaskCompletionSource<List<NodeEvent>?> taskCompletionSource = new();
                Task task = mainWindow.LoadNodeEventsAsync(x => taskCompletionSource.Task);
                Assert.False(task.IsCompleted);
                Assert.Equal(Visibility.Visible, Named<StackPanel>(mainWindow, "StackPanel_Loading").Visibility);
                Assert.Equal("Not read yet.", ShownText(mainWindow, "TextBlock_ActivityStatus"));

                NodeEvent nodeEvent_Old = EventAt(DateTimeOffset.Now.AddDays(-3), NodeEventSeverity.Info, "The older one.");
                NodeEvent nodeEvent_New = EventAt(DateTimeOffset.Now, NodeEventSeverity.Security, "The newer one.");
                taskCompletionSource.SetResult([nodeEvent_Old, nodeEvent_New]);
                await task;

                ListBox listBox = Named<ListBox>(mainWindow, "ListBox_Activity");
                Assert.Equal(Visibility.Collapsed, Named<StackPanel>(mainWindow, "StackPanel_Loading").Visibility);
                Assert.Equal(Visibility.Visible, listBox.Visibility);
                Assert.Null(ShownText(mainWindow, "TextBlock_ActivityStatus"));
                Assert.Equal([nodeEvent_New.Id, nodeEvent_Old.Id], listBox.Items.Cast<ListBoxItem>().Select(x => (Guid)x.Tag));
                Assert.StartsWith("The newer one., today ", AutomationProperties.GetName((ListBoxItem)listBox.Items[0]));

                mainWindow.Close();
            });
        }

        /// <summary>
        /// A failed read says "unknown" and never shows an empty list; a failed refresh keeps the list and says that newer events may be missing; an empty read says there is no activity.
        /// </summary>
        [Fact]
        public void NodeActivityWindow_FailedReadSaysUnknown()
        {
            RunSta(async () =>
            {
                const string unknown = "Unknown: the activity could not be read.";
                MainWindow mainWindow = new();
                mainWindow.SetData(new NodeSettingOptions(), null, true);
                ListBox listBox = Named<ListBox>(mainWindow, "ListBox_Activity");

                await mainWindow.LoadNodeEventsAsync(x => Task.FromException<List<NodeEvent>?>(new InvalidOperationException("Failed.")));
                Assert.Equal(unknown, ShownText(mainWindow, "TextBlock_ActivityStatus"));
                Assert.Equal(Visibility.Collapsed, listBox.Visibility);
                Assert.Equal(Visibility.Collapsed, Named<StackPanel>(mainWindow, "StackPanel_Loading").Visibility);

                await mainWindow.LoadNodeEventsAsync(x => Task.FromResult<List<NodeEvent>?>(null));
                Assert.Equal(unknown, ShownText(mainWindow, "TextBlock_ActivityStatus"));

                await mainWindow.LoadNodeEventsAsync(x => Task.FromResult<List<NodeEvent>?>([]));
                Assert.Equal("No activity in the last 30 days.", ShownText(mainWindow, "TextBlock_ActivityStatus"));

                mainWindow.SetNodeEvents([], true);
                Assert.Equal(unknown, ShownText(mainWindow, "TextBlock_ActivityStatus"));

                mainWindow.SetNodeEvents([EventAt(DateTimeOffset.Now)]);
                await mainWindow.LoadNodeEventsAsync(x => Task.FromException<List<NodeEvent>?>(new InvalidOperationException("Failed.")));
                Assert.Single(listBox.Items);
                Assert.Equal("Could not be refreshed: newer events may be missing.", ShownText(mainWindow, "TextBlock_ActivityStatus"));

                mainWindow.Close();
            });
        }

        /// <summary>
        /// Closing the window before the events arrive cancels the read, and what arrives afterwards is not shown.
        /// </summary>
        [Fact]
        public void NodeActivityWindow_ClosedBeforeTheDataArrives()
        {
            RunSta(async () =>
            {
                MainWindow mainWindow = new();
                mainWindow.SetData(new NodeSettingOptions(), null, true);

                CancellationToken cancellationToken = default;
                Task task_Cancelled = mainWindow.LoadNodeEventsAsync(async x =>
                {
                    cancellationToken = x;
                    await Task.Delay(Timeout.InfiniteTimeSpan, x);
                    return [];
                });

                // A read that does not look at its token.
                TaskCompletionSource<List<NodeEvent>?> taskCompletionSource = new();
                Task task_Late = mainWindow.LoadNodeEventsAsync(x => taskCompletionSource.Task);

                mainWindow.Close();
                Assert.True(cancellationToken.IsCancellationRequested);
                await task_Cancelled;

                taskCompletionSource.SetResult([EventAt(DateTimeOffset.Now)]);
                await task_Late;

                Assert.Empty(Named<ListBox>(mainWindow, "ListBox_Activity").Items);
                Assert.Equal("Not read yet.", ShownText(mainWindow, "TextBlock_ActivityStatus"));
                Assert.Equal(Visibility.Collapsed, Named<StackPanel>(mainWindow, "StackPanel_Loading").Visibility);

                await mainWindow.LoadNodeEventsAsync(x => throw new InvalidOperationException("A closed window reads nothing."));
                Assert.Equal("Not read yet.", ShownText(mainWindow, "TextBlock_ActivityStatus"));
            });
        }

        /// <summary>
        /// The event of a clicked toast is marked, also when it arrives after the click; the summary toast marks none; a new pairing forgets the events of the earlier one.
        /// </summary>
        [Fact]
        public void NodeActivityWindow_MarksTheEventOfAToast()
        {
            RunSta(() =>
            {
                MainWindow mainWindow = new();
                mainWindow.SetData(new NodeSettingOptions(), null, true);
                mainWindow.SetSessionState(NodeSessionState.Connected);
                ListBox listBox = Named<ListBox>(mainWindow, "ListBox_Activity");
                NodeEvent nodeEvent = EventAt(DateTimeOffset.Now.AddHours(-2));
                NodeEvent nodeEvent_Other = EventAt(DateTimeOffset.Now);

                mainWindow.ShowNodeEvent(nodeEvent.Id);
                Assert.Null(listBox.SelectedItem);

                mainWindow.SetNodeEvents([nodeEvent_Other, nodeEvent]);
                Assert.Equal(nodeEvent.Id, Assert.IsType<ListBoxItem>(listBox.SelectedItem).Tag);

                mainWindow.ShowNodeEvent(nodeEvent_Other.Id);
                Assert.Equal(nodeEvent_Other.Id, Assert.IsType<ListBoxItem>(listBox.SelectedItem).Tag);

                listBox.SelectedIndex = -1;
                mainWindow.ShowNodeEvent(Guid.Empty);
                Assert.Null(listBox.SelectedItem);

                mainWindow.SetData(new NodeSettingOptions(), null, true);
                Assert.Empty(listBox.Items);
                Assert.Equal("Not read yet.", ShownText(mainWindow, "TextBlock_ActivityStatus"));

                mainWindow.Close();
                return Task.CompletedTask;
            });
        }
    }
}
