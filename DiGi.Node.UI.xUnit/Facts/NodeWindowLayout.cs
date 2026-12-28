using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // What the frame and the title bar of a resizable window take from its size.
        private const double FrameWidth = 16;

        private const double FrameHeight = 39;

        /// <summary>
        /// The main window laid out off screen at its width (520) and a height of 480: in every state of the Activity list and of the connection, each shown button, box and text has a size, is not cut off and is inside the window or reachable by scrolling.
        /// </summary>
        [Fact]
        public void NodeWindowLayout_MainWindow()
        {
            RunSta(async () =>
            {
                MainWindow mainWindow = new();
                double width = mainWindow.Width - FrameWidth;
                const double height = 480 - FrameHeight;

                mainWindow.SetData(new NodeSettingOptions() { DisplayName = new string('W', 60) }, null, false);
                AssertLaidOut(mainWindow, width, height, "Button_Connect", "Button_Rename", "Button_Pause", "Button_MoreSettings", "Button_Diagnostics", "Button_AboutData", "Button_Licence");

                mainWindow.ShowPairing();
                mainWindow.ShowPairingCode("ABCD-2345", "https://gis.example.test/user/settings/nodes/pair?code=ABCD-2345");
                AssertLaidOut(mainWindow, width, height, "TextBox_UserCode", "TextBox_PairingAddress", "Button_OpenPairingPage", "Button_CancelPairing");
                mainWindow.EndPairing("The code was not approved in time. Start again to get a new one.");

                // Not read.
                mainWindow.SetData(new NodeSettingOptions(), null, true);
                mainWindow.SetSessionState(NodeSessionState.Connected);
                mainWindow.SetVersion("0.1.0");
                mainWindow.SetSpecification(new FakeNodeMachine().Specification());
                mainWindow.SetHeartbeat(true, false, null, null, NodeBusyReason.Undefined);
                AssertLaidOut(mainWindow, width, height, "TextBlock_State", "TextBlock_Budget", "Button_BudgetChange", "Button_BudgetClose", "TextBlock_ActivityStatus", "Button_Remove", "Button_AboutData");

                // Pending.
                TaskCompletionSource<List<NodeEvent>?> taskCompletionSource = new();
                Task task = mainWindow.LoadNodeEventsAsync(x => taskCompletionSource.Task);
                AssertLaidOut(mainWindow, width, height, "StackPanel_Loading", "TextBlock_ActivityStatus", "Button_Remove");

                // Completed.
                taskCompletionSource.SetResult([.. Enumerable.Range(0, 30).Select(x => EventAt(DateTimeOffset.Now.AddHours(-x), NodeEventSeverity.Security, string.Join(' ', Enumerable.Repeat("A long line of an event.", 8))))]);
                await task;
                AssertLaidOut(mainWindow, width, height, "ListBox_Activity", "Button_Remove", "Button_AboutData");

                // Failed, with the list of the read before and without one.
                await mainWindow.LoadNodeEventsAsync(x => Task.FromException<List<NodeEvent>?>(new InvalidOperationException("Failed.")));
                AssertLaidOut(mainWindow, width, height, "ListBox_Activity", "TextBlock_ActivityStatus");
                mainWindow.SetData(new NodeSettingOptions(), null, true);
                mainWindow.SetWorkerHost(true, false);
                await mainWindow.LoadNodeEventsAsync(x => Task.FromResult<List<NodeEvent>?>(null));
                AssertLaidOut(mainWindow, width, height, "TextBlock_ActivityStatus", "Border_Sandbox", "Button_Remove");

                // The longest text of the button beside the speed, and an offline job.
                mainWindow.SetWorkerHost(true, true);
                mainWindow.SetMeasuring(false, true);
                mainWindow.SetJobs([new NodeJobInfo(Guid.NewGuid(), new string('W', 80), 4210, 12000, null, "a@example.test", true, true, true, false) { NodeSandboxMode = NodeSandboxMode.AppContainer, TimeLeft = new TimeSpan(23, 59, 0) }], true);
                AssertLaidOut(mainWindow, width, height, "TextBlock_Specification", "Button_Measure", "ScrollViewer_Jobs", "Button_Remove");
                mainWindow.SetJobs(null, false);

                // Closed before the data arrives.
                TaskCompletionSource<List<NodeEvent>?> taskCompletionSource_Late = new();
                Task task_Late = mainWindow.LoadNodeEventsAsync(x => taskCompletionSource_Late.Task);
                mainWindow.Close();
                taskCompletionSource_Late.SetResult([EventAt(DateTimeOffset.Now)]);
                await task_Late;
                AssertLaidOut(mainWindow, width, height, "TextBlock_ActivityStatus");
                Assert.Equal(Visibility.Collapsed, Named<StackPanel>(mainWindow, "StackPanel_Loading").Visibility);
            });
        }

        /// <summary>
        /// The settings window laid out off screen at its width (560) and a height of 400, with every row shown and an error: Save, Cancel and the error stay inside, every row is reachable by scrolling and nothing is cut off.
        /// </summary>
        [Fact]
        public void NodeWindowLayout_SettingsWindow()
        {
            RunSta(() =>
            {
                // Saving needs the main window as its owner; nothing is written while a value is refused.
                string directoryPath = NewNodeDirectory();
                MainWindow mainWindow = new();
                mainWindow.SetData(new NodeSettingOptions() { OnlyWhenIdle = true }, Path.Combine(directoryPath, "settings.json"), false);
                mainWindow.SetSpecification(new NodeSpecification(null, 65536, null, 200, null, 26100, null, null, true, null));
                SettingsWindow settingsWindow = mainWindow.CreateSettingsWindow();
                double width = settingsWindow.Width - FrameWidth;
                const double height = 400 - FrameHeight;

                string[] names = [.. SettingProperties().Select(x => "Button_Reset_" + x.Name), "Button_Save", "Button_Cancel"];
                AssertLaidOut(settingsWindow, width, height, names);

                Named<TextBox>(settingsWindow, "TextBox_InUseCpuPercent").Text = "90";
                Named<TextBox>(settingsWindow, "TextBox_MaxCpuPercent").Text = "10";
                Assert.False(settingsWindow.Save());
                AssertLaidOut(settingsWindow, width, height, [.. names, "TextBlock_Error"]);

                mainWindow.Close();
                Directory.Delete(directoryPath, true);

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// The problem report window laid out off screen at 640 x 520, before and after copying: the notes, the text, both buttons and the result are inside and nothing is cut off.
        /// </summary>
        [Fact]
        public void NodeWindowLayout_ProblemReportWindow()
        {
            RunSta(() =>
            {
                string text = string.Join("\r\n", Enumerable.Range(0, 300).Select(x => "line " + x + " " + new string('x', 200)));
                ProblemReportWindow problemReportWindow = new(text, "problem.reports@example.test", "subject", x => true, x => false);
                double width = problemReportWindow.Width - FrameWidth;
                double height = problemReportWindow.Height - FrameHeight;

                AssertLaidOut(problemReportWindow, width, height, "TextBox_Text", "Button_Send", "Button_Close");

                Assert.False(problemReportWindow.CopyAndOpen());
                AssertLaidOut(problemReportWindow, width, height, "TextBox_Text", "Button_Send", "Button_Close", "TextBlock_Result");

                return Task.CompletedTask;
            });
        }

        // Lays the content of a window out without showing it, and checks every shown button, box and text and the named parts.
        private static void AssertLaidOut(Window window, double width, double height, params string[] names)
        {
            FrameworkElement frameworkElement_Root = (FrameworkElement)window.Content;
            frameworkElement_Root.Measure(new Size(width, height));
            frameworkElement_Root.Arrange(new Rect(0, 0, width, height));
            frameworkElement_Root.UpdateLayout();

            // The margin of the content is inside the window too.
            double right = frameworkElement_Root.Margin.Left + width;
            double bottom = frameworkElement_Root.Margin.Top + height;

            List<FrameworkElement> frameworkElements = [.. ShownElements(frameworkElement_Root).Where(x => x is ButtonBase or TextBox || x is TextBlock textBlock && textBlock.Text.Length > 0)];
            Assert.NotEmpty(frameworkElements);

            foreach (string name in names)
            {
                FrameworkElement frameworkElement = Named<FrameworkElement>(window, name);
                Assert.True(ShownElements(frameworkElement_Root).Contains(frameworkElement), name + " is not shown.");
                frameworkElements.Add(frameworkElement);
            }

            foreach (FrameworkElement frameworkElement in frameworkElements)
            {
                // The parts of a scroll bar and of the template of a box are not of this window.
                if (frameworkElement.TemplatedParent is ScrollBar or Track or TextBoxBase || frameworkElement is RepeatButton)
                {
                    continue;
                }

                string description = $"{frameworkElement.GetType().Name} {frameworkElement.Name} '{(frameworkElement as TextBlock)?.Text ?? (frameworkElement as ContentControl)?.Content as string}'";
                Assert.True(frameworkElement.ActualWidth > 0 && frameworkElement.ActualHeight > 0, description + " has no size.");

                Rect rect = frameworkElement.TransformToAncestor(frameworkElement_Root).TransformBounds(new Rect(frameworkElement.RenderSize));
                rect.Offset(frameworkElement_Root.Margin.Left, frameworkElement_Root.Margin.Top);
                Assert.True(rect.Left >= -0.5 && rect.Right <= right + 0.5, $"{description} is outside sideways: {rect.Left} to {rect.Right} of {right}.");

                if (!HasParent<ScrollViewer>(frameworkElement, frameworkElement_Root))
                {
                    Assert.True(rect.Top >= -0.5 && rect.Bottom <= bottom + 0.5, $"{description} is outside: {rect.Top} to {rect.Bottom} of {bottom}.");
                }

            }

            // Windows Presentation Foundation clips what did not get the room it needs; what scrolls, and a text with an ellipsis, is cut on purpose.
            foreach (FrameworkElement frameworkElement in ShownElements(frameworkElement_Root))
            {
                if (frameworkElement is ScrollViewer or ScrollContentPresenter || frameworkElement.TemplatedParent is ScrollBar or Track or TextBoxBase or ProgressBar or TabControl || frameworkElement is TextBlock { TextTrimming: not TextTrimming.None } || HasParent<TextBoxBase>(frameworkElement, frameworkElement_Root))
                {
                    continue;
                }

                Assert.True(LayoutInformation.GetLayoutClip(frameworkElement) is null, $"{frameworkElement.GetType().Name} {frameworkElement.Name} '{(frameworkElement as TextBlock)?.Text}' is cut off.");
            }
        }

        // Whether the element is inside an element of the kind, below the root or as the root itself.
        private static bool HasParent<T>(DependencyObject dependencyObject, DependencyObject dependencyObject_Root)
            where T : DependencyObject
        {
            for (DependencyObject? parent = VisualTreeHelper.GetParent(dependencyObject); parent is not null && parent != dependencyObject_Root; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is T)
                {
                    return true;
                }
            }

            return dependencyObject_Root is T;
        }

        // The elements whose own visibility and that of every parent is Visible; IsVisible is false in a window that is not shown.
        private static IEnumerable<FrameworkElement> ShownElements(DependencyObject dependencyObject)
        {
            if (dependencyObject is UIElement uIElement && uIElement.Visibility != Visibility.Visible)
            {
                yield break;
            }

            if (dependencyObject is FrameworkElement frameworkElement)
            {
                yield return frameworkElement;
            }

            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(dependencyObject); i++)
            {
                foreach (FrameworkElement frameworkElement_Child in ShownElements(VisualTreeHelper.GetChild(dependencyObject, i)))
                {
                    yield return frameworkElement_Child;
                }
            }
        }
    }
}
