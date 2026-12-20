using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.UI.Classes;
using DiGi.GIS.PostgreSQL.UI.Enums;
using DiGi.GIS.PostgreSQL.UI.Windows;
using DiGi.PostgreSQL.Classes;
using DiGi.UI.WPF.Interfaces;
using DiGi.User.Enums;
using DiGi.User.PostgreSQL.Classes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Size = System.Windows.Size;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what <see cref="PostgreSQLUserAssistantAccessWindow"/> reports: nothing while no selection was changed, only the changed accounts afterwards, and nothing again for an account set back to its value. Each account offers Off, own models and all models, and never Undefined.
        /// </summary>
        [Fact]
        public void PostgreSQLUserAssistantAccessWindow_Changes()
        {
            List<KeyValuePair<string, AssistantAccess>>? changes_Opened = null;
            List<KeyValuePair<string, AssistantAccess>>? changes_Changed = null;
            List<KeyValuePair<string, AssistantAccess>>? changes_Reverted = null;
            List<object?>? tags = null;
            List<int>? indexes = null;

            Exception? exception = RunSTA(() =>
            {
                PostgreSQLUserAssistantAccessWindow postgreSQLUserAssistantAccessWindow = new(AssistantAccesses());
                List<ComboBox> comboBoxes = [.. postgreSQLUserAssistantAccessWindow.StackPanel_Users.Children.OfType<DockPanel>().Select(x => x.Children.OfType<ComboBox>().Single())];

                tags = [.. comboBoxes[0].Items.OfType<ComboBoxItem>().Select(x => x.Tag)];
                indexes = [.. comboBoxes.Select(x => x.SelectedIndex)];
                changes_Opened = postgreSQLUserAssistantAccessWindow.Changes;

                comboBoxes[0].SelectedIndex = 1;
                comboBoxes[2].SelectedIndex = 0;
                changes_Changed = postgreSQLUserAssistantAccessWindow.Changes;

                comboBoxes[0].SelectedIndex = 0;
                changes_Reverted = postgreSQLUserAssistantAccessWindow.Changes;
            });

            Assert.Null(exception);
            Assert.Equal([AssistantAccess.Off, AssistantAccess.OwnModels, AssistantAccess.AllModels], tags!);
            Assert.Equal([0, 1, 2], indexes!);
            Assert.Empty(changes_Opened!);
            Assert.Equal([new("a@example.com", AssistantAccess.OwnModels), new("c@example.com", AssistantAccess.Off)], changes_Changed!);
            Assert.Equal([new("c@example.com", AssistantAccess.Off)], changes_Reverted!);
        }

        /// <summary>
        /// Verifies the layout of <see cref="PostgreSQLUserAssistantAccessWindow"/> at its default and minimum size: no control is lost or outside the window and no caption is cut, and with more accounts than fit the list scrolls and the buttons stay below it.
        /// </summary>
        [Fact]
        public void PostgreSQLUserAssistantAccessWindow_Layout()
        {
            List<string> failures = [];

            Exception? exception = RunSTA(() =>
            {
                foreach (int count in new int[] { 3, 60 })
                {
                    List<KeyValuePair<string, AssistantAccess>> assistantAccesses = count == 3 ? AssistantAccesses() : [.. Enumerable.Range(0, count).Select(x => new KeyValuePair<string, AssistantAccess>($"a.very.long.address.that.does.not.fit.{x}@subdomain.example.com", AssistantAccess.Off))];
                    PostgreSQLUserAssistantAccessWindow postgreSQLUserAssistantAccessWindow = new(assistantAccesses);
                    FrameworkElement root = (FrameworkElement)postgreSQLUserAssistantAccessWindow.Content;
                    postgreSQLUserAssistantAccessWindow.Content = null;

                    // A single-border window takes about 16 px of width and 39 px of height for its frame and caption.
                    Size size_Default = new(postgreSQLUserAssistantAccessWindow.Width - 16, postgreSQLUserAssistantAccessWindow.Height - 39);
                    Size size_Min = new(postgreSQLUserAssistantAccessWindow.MinWidth - 16, postgreSQLUserAssistantAccessWindow.MinHeight - 39);

                    foreach (Size size in new Size[] { size_Default, size_Min })
                    {
                        root.Measure(size);
                        root.Arrange(new Rect(size));
                        root.UpdateLayout();

                        ScrollViewer scrollViewer = postgreSQLUserAssistantAccessWindow.ScrollViewer_Users;
                        if (count == 3)
                        {
                            SolarRadiationOptionsWindowLayoutFailures(nameof(PostgreSQLUserAssistantAccessWindow), size, root, root, failures);
                        }
                        else if (scrollViewer.ScrollableHeight <= 0)
                        {
                            failures.Add($"at {size}: {count} accounts do not scroll");
                        }

                        double bottom = scrollViewer.TransformToAncestor(root).TransformBounds(new Rect(scrollViewer.RenderSize)).Bottom;
                        Rect rect_OK = postgreSQLUserAssistantAccessWindow.Button_OK.TransformToAncestor(root).TransformBounds(new Rect(postgreSQLUserAssistantAccessWindow.Button_OK.RenderSize));
                        if (bottom > rect_OK.Top + 0.5 || rect_OK.Bottom > size.Height + 0.5)
                        {
                            failures.Add($"at {size}: the list ends at {bottom:F0} px and OK lies at {rect_OK}");
                        }

                        foreach (DockPanel dockPanel in postgreSQLUserAssistantAccessWindow.StackPanel_Users.Children.OfType<DockPanel>())
                        {
                            if (dockPanel.Children.OfType<ComboBox>().Single().ActualWidth < 179 || dockPanel.Children.OfType<TextBlock>().Single().ActualWidth < 100)
                            {
                                failures.Add($"at {size}: a row of {count} has no room for its address and its selection");
                                break;
                            }
                        }
                    }
                }
            });

            Assert.Null(exception);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        /// <summary>
        /// Verifies the list of the accounts still without a value in <see cref="PostgreSQLUserAssistantAccessWindow"/>: an account nobody has chosen a value for yet is named there with the count, an account with a value is not, and choosing a value for one - <see cref="AssistantAccess.Off"/> included - takes it out at once and becomes a change, while an untouched one stays in the list and writes nothing. An account without a value starts with no selection at all.
        /// </summary>
        [Fact]
        public void PostgreSQLUserAssistantAccessWindow_WithoutValue()
        {
            List<int>? indexes_Opened = null;
            string? withoutValue_Opened = null;
            string? withoutValue_ChosenOff = null;
            string? withoutValue_ChosenAll = null;
            List<KeyValuePair<string, AssistantAccess>>? changes_Untouched = null;
            List<KeyValuePair<string, AssistantAccess>>? changes_ChosenOff = null;

            Exception? exception = RunSTA(() =>
            {
                PostgreSQLUserAssistantAccessWindow postgreSQLUserAssistantAccessWindow = new([new("a@example.com", AssistantAccess.Undefined), new("b@example.com", AssistantAccess.Off), new("c@example.com", AssistantAccess.Undefined)]);
                List<ComboBox> comboBoxes = [.. postgreSQLUserAssistantAccessWindow.StackPanel_Users.Children.OfType<DockPanel>().Select(x => x.Children.OfType<ComboBox>().Single())];

                // An account without a value starts with no selection: a value counts as chosen only when the
                // operator picks one, and an untouched row writes nothing.
                indexes_Opened = [.. comboBoxes.Select(x => x.SelectedIndex)];
                withoutValue_Opened = postgreSQLUserAssistantAccessWindow.TextBlock_WithoutValue.Text;
                changes_Untouched = postgreSQLUserAssistantAccessWindow.Changes;

                // The choice Off takes an account out of the list like any other choice, and becomes a change.
                comboBoxes[0].SelectedIndex = 0;
                withoutValue_ChosenOff = postgreSQLUserAssistantAccessWindow.TextBlock_WithoutValue.Text;
                changes_ChosenOff = postgreSQLUserAssistantAccessWindow.Changes;

                comboBoxes[2].SelectedIndex = 2;
                withoutValue_ChosenAll = postgreSQLUserAssistantAccessWindow.TextBlock_WithoutValue.Text;
            });

            Assert.Null(exception);
            Assert.Equal([-1, 0, -1], indexes_Opened!);
            Assert.Contains("2 account(s) still without a value", withoutValue_Opened!);
            Assert.Contains("a@example.com", withoutValue_Opened!);
            Assert.Contains("c@example.com", withoutValue_Opened!);
            Assert.DoesNotContain("b@example.com", withoutValue_Opened!);
            Assert.Empty(changes_Untouched!);
            Assert.Contains("1 account(s) still without a value", withoutValue_ChosenOff!);
            Assert.Contains("c@example.com", withoutValue_ChosenOff!);
            Assert.DoesNotContain("a@example.com", withoutValue_ChosenOff!);
            Assert.Equal([new("a@example.com", AssistantAccess.Off)], changes_ChosenOff!);
            Assert.Equal(string.Empty, withoutValue_ChosenAll!);
        }

        /// <summary>
        /// Tests that the assistant access task is offered on the server tab where a user database is named, and nowhere else.
        /// </summary>
        [Fact]
        public void VisualBackgroundTasks_UIPostgreSQLUserAssistantAccessTask()
        {
            UserPostgreSQLConverterManager userPostgreSQLConverterManager = new();
            Assert.True(userPostgreSQLConverterManager.Add(new UserPostgreSQLConverter(new ConnectionData("localhost", "test-mock-user", "test-mock-password", "user", 5432))));

            Assert.True(IsOffered(userPostgreSQLConverterManager, Mode.Server));
            Assert.False(IsOffered(userPostgreSQLConverterManager, Mode.Client));
            Assert.False(IsOffered(new UserPostgreSQLConverterManager(), Mode.Server));
            Assert.False(IsOffered(null, Mode.Server));

            static bool IsOffered(UserPostgreSQLConverterManager? userPostgreSQLConverterManager, Mode mode)
            {
                List<IVisualBackgroundTask>? visualBackgroundTasks = Create.VisualBackgroundTasks(new GISPostgreSQLConverterManager(), userPostgreSQLConverterManager, null, mode);
                Assert.NotNull(visualBackgroundTasks);
                return visualBackgroundTasks.Any(x => x.TypeName == typeof(UIPostgreSQLUserAssistantAccessTask).Name);
            }
        }

        private static List<KeyValuePair<string, AssistantAccess>> AssistantAccesses()
        {
            return [new("a@example.com", AssistantAccess.Off), new("b@example.com", AssistantAccess.OwnModels), new("c@example.com", AssistantAccess.AllModels)];
        }
    }
}
