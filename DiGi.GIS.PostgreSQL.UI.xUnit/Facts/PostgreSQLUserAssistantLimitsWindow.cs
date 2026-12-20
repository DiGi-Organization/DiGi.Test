using DiGi.GIS.PostgreSQL.UI.Windows;
using DiGi.User.Classes;
using DiGi.User.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what <see cref="PostgreSQLUserAssistantLimitsWindow"/> offers and accepts: every key of the list in code with its default and its range beside the value field, the value stored for everybody prefilled and the one stored for the account prefilled when one is chosen, a value at both ends of every range accepted and read back as typed, and "Reset to default" read as the value that takes the stored row away.
        /// </summary>
        [Fact]
        public void PostgreSQLUserAssistantLimitsWindow_Values()
        {
            List<string> hints = [];
            List<string> values_Everybody = [];
            List<string> values_Account = [];
            List<(string Key, long? Value)>? changes_Minimum = null;
            List<(string Key, long? Value)>? changes_Maximum = null;
            List<(string Key, long? Value)>? changes_Reset = null;
            AssistantSettingSource source_Everybody = AssistantSettingSource.Undefined;
            AssistantSettingSource source_Account = AssistantSettingSource.Undefined;
            string? email_Everybody = "not read";
            string? email_Account = "not read";

            Exception? exception = RunSTA(() =>
            {
                PostgreSQLUserAssistantLimitsWindow postgreSQLUserAssistantLimitsWindow = new(["a@example.com", "b@example.com"], new Dictionary<string, List<AssistantSettingResult>>()
                {
                    { "a@example.com", AssistantSettingResults(120, 30) },
                    { "b@example.com", AssistantSettingResults(120, null) },
                });

                List<(string Key, TextBox TextBox, CheckBox CheckBox_Reset)> rows = Rows(postgreSQLUserAssistantLimitsWindow);
                hints.AddRange(rows.ConvertAll(x => Text(postgreSQLUserAssistantLimitsWindow, x.Key)));
                values_Everybody.AddRange(rows.ConvertAll(x => x.TextBox.Text));
                source_Everybody = postgreSQLUserAssistantLimitsWindow.Source;
                email_Everybody = postgreSQLUserAssistantLimitsWindow.Email;

                // Choosing an account prefills its own stored value; the value for everybody stays for its own
                // scope.
                postgreSQLUserAssistantLimitsWindow.RadioButton_Account.IsChecked = true;
                values_Account.AddRange(rows.ConvertAll(x => x.TextBox.Text));
                source_Account = postgreSQLUserAssistantLimitsWindow.Source;
                email_Account = postgreSQLUserAssistantLimitsWindow.Email;

                postgreSQLUserAssistantLimitsWindow.RadioButton_Everybody.IsChecked = true;

                // A value at both ends of every range is accepted and read back as typed.
                rows = Rows(postgreSQLUserAssistantLimitsWindow);
                for (int i = 0; i < rows.Count; i++)
                {
                    rows[i].TextBox.Text = Minimum(rows[i].Key).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                postgreSQLUserAssistantLimitsWindow.TextBox_Reason.Text = "test";
                postgreSQLUserAssistantLimitsWindow.TryGetChanges(out changes_Minimum, out _);

                for (int i = 0; i < rows.Count; i++)
                {
                    rows[i].TextBox.Text = Maximum(rows[i].Key).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                postgreSQLUserAssistantLimitsWindow.TryGetChanges(out changes_Maximum, out _);

                // "Reset to default" is read as the value that takes the stored row away.
                foreach ((string _, TextBox textBox, CheckBox _) in rows)
                {
                    textBox.Text = string.Empty;
                }

                rows[0].CheckBox_Reset.IsChecked = true;
                postgreSQLUserAssistantLimitsWindow.TryGetChanges(out changes_Reset, out _);
            });

            Assert.Null(exception);
            List<AssistantSettingDefinition> assistantSettingDefinitions = User.Create.AssistantSettingDefinitions();
            for (int i = 0; i < assistantSettingDefinitions.Count; i++)
            {
                Assert.Contains(assistantSettingDefinitions[i].Key!, hints[i]);
                Assert.Contains($"default {assistantSettingDefinitions[i].DefaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture)}", hints[i]);
                Assert.Contains($"range {assistantSettingDefinitions[i].Minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)} to {assistantSettingDefinitions[i].Maximum.ToString(System.Globalization.CultureInfo.InvariantCulture)}", hints[i]);
            }

            // The value for everybody is prefilled from what is stored for everybody ...
            Assert.Equal(["120", "120", "120", "120", "120"], values_Everybody);
            Assert.Equal(AssistantSettingSource.Platform, source_Everybody);
            Assert.Null(email_Everybody);

            // ... and the value of the chosen account from what is stored for it.
            Assert.Equal(["30", "30", "30", "30", "30"], values_Account);
            Assert.Equal(AssistantSettingSource.Account, source_Account);
            Assert.Equal("a@example.com", email_Account);

            for (int i = 0; i < assistantSettingDefinitions.Count; i++)
            {
                Assert.Equal((assistantSettingDefinitions[i].Key, (long?)assistantSettingDefinitions[i].Minimum), changes_Minimum![i]);
                Assert.Equal((assistantSettingDefinitions[i].Key, (long?)assistantSettingDefinitions[i].Maximum), changes_Maximum![i]);
            }

            Assert.Equal((assistantSettingDefinitions[0].Key, (long?)null), changes_Reset![0]);
            Assert.Single(changes_Reset!);
        }

        /// <summary>
        /// Verifies what <see cref="PostgreSQLUserAssistantLimitsWindow"/> refuses: a value one step beyond either end of a range, with the key and the range named in the refusal, a text that is not a number, and a change with no reason - each leaving the caller nothing to write. A reason turns the same change into an accepted one.
        /// </summary>
        [Fact]
        public void PostgreSQLUserAssistantLimitsWindow_Refusals()
        {
            List<string> refusals_Below = [];
            List<string> refusals_Above = [];
            string? refusal_Text = null;
            string? refusal_Reason = null;
            bool accepted_WithReason = false;
            List<(string Key, long? Value)>? values_Refused = null;

            Exception? exception = RunSTA(() =>
            {
                PostgreSQLUserAssistantLimitsWindow postgreSQLUserAssistantLimitsWindow = new(["a@example.com"], new Dictionary<string, List<AssistantSettingResult>>()
                {
                    { "a@example.com", AssistantSettingResults(null, null) },
                });

                List<(string Key, TextBox TextBox, CheckBox CheckBox_Reset)> rows = Rows(postgreSQLUserAssistantLimitsWindow);

                // Every probe starts from a clean window, so each refusal names the row it was made for.
                for (int i = 0; i < rows.Count; i++)
                {
                    Clear(rows);
                    rows[i].TextBox.Text = (Minimum(rows[i].Key) - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    postgreSQLUserAssistantLimitsWindow.TextBox_Reason.Text = "test";
                    postgreSQLUserAssistantLimitsWindow.TryGetChanges(out _, out string? refusal);
                    refusals_Below.Add(refusal ?? string.Empty);

                    rows[i].TextBox.Text = (Maximum(rows[i].Key) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    postgreSQLUserAssistantLimitsWindow.TryGetChanges(out _, out refusal);
                    refusals_Above.Add(refusal ?? string.Empty);
                }

                Clear(rows);
                rows[0].TextBox.Text = "not a number";
                postgreSQLUserAssistantLimitsWindow.TryGetChanges(out values_Refused, out refusal_Text);

                Clear(rows);
                rows[0].TextBox.Text = "10";
                postgreSQLUserAssistantLimitsWindow.TextBox_Reason.Text = string.Empty;
                postgreSQLUserAssistantLimitsWindow.TryGetChanges(out _, out refusal_Reason);

                postgreSQLUserAssistantLimitsWindow.TextBox_Reason.Text = "because";
                accepted_WithReason = postgreSQLUserAssistantLimitsWindow.TryGetChanges(out _, out _);
            });

            Assert.Null(exception);
            List<AssistantSettingDefinition> assistantSettingDefinitions = User.Create.AssistantSettingDefinitions();
            for (int i = 0; i < assistantSettingDefinitions.Count; i++)
            {
                Assert.Contains(assistantSettingDefinitions[i].Key!, refusals_Below[i]);
                Assert.Contains(assistantSettingDefinitions[i].Key!, refusals_Above[i]);
                Assert.Contains($"range {assistantSettingDefinitions[i].Minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)} to {assistantSettingDefinitions[i].Maximum.ToString(System.Globalization.CultureInfo.InvariantCulture)}", refusals_Below[i]);
                Assert.Contains($"range {assistantSettingDefinitions[i].Minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)} to {assistantSettingDefinitions[i].Maximum.ToString(System.Globalization.CultureInfo.InvariantCulture)}", refusals_Above[i]);
            }

            Assert.Contains("is not a number", refusal_Text!);
            Assert.Null(values_Refused);
            Assert.Contains("reason", refusal_Reason!);
            Assert.True(accepted_WithReason);
        }

        private static void Clear(List<(string Key, TextBox TextBox, CheckBox CheckBox_Reset)> rows)
        {
            foreach ((string _, TextBox textBox, CheckBox checkBox_Reset) in rows)
            {
                textBox.Text = string.Empty;
                checkBox_Reset.IsChecked = false;
            }
        }

        private static List<AssistantSettingResult> AssistantSettingResults(long? platformValue, long? accountValue)
        {
            List<AssistantSettingResult> result = [];
            foreach (AssistantSettingDefinition assistantSettingDefinition in User.Create.AssistantSettingDefinitions())
            {
                long allowed = accountValue ?? platformValue ?? assistantSettingDefinition.DefaultValue;
                result.Add(new AssistantSettingResult(assistantSettingDefinition.Key, allowed, platformValue is null && accountValue is null ? AssistantSettingSource.Undefined : AssistantSettingSource.Platform, allowed, platformValue, accountValue, null, assistantSettingDefinition.DefaultValue, assistantSettingDefinition.Minimum, assistantSettingDefinition.Maximum));
            }

            return result;
        }

        private static long Maximum(string key)
        {
            foreach (AssistantSettingDefinition assistantSettingDefinition in User.Create.AssistantSettingDefinitions())
            {
                if (assistantSettingDefinition.Key == key)
                {
                    return assistantSettingDefinition.Maximum;
                }
            }

            return 0;
        }

        private static long Minimum(string key)
        {
            foreach (AssistantSettingDefinition assistantSettingDefinition in User.Create.AssistantSettingDefinitions())
            {
                if (assistantSettingDefinition.Key == key)
                {
                    return assistantSettingDefinition.Minimum;
                }
            }

            return 0;
        }

        private static List<(string Key, TextBox TextBox, CheckBox CheckBox_Reset)> Rows(PostgreSQLUserAssistantLimitsWindow postgreSQLUserAssistantLimitsWindow)
        {
            List<(string Key, TextBox TextBox, CheckBox CheckBox_Reset)> result = [];
            foreach (DockPanel dockPanel in postgreSQLUserAssistantLimitsWindow.StackPanel_Limits.Children.OfType<DockPanel>())
            {
                TextBox textBox = dockPanel.Children.OfType<TextBox>().Single();
                CheckBox checkBox_Reset = dockPanel.Children.OfType<CheckBox>().Single();
                result.Add((System.Windows.Automation.AutomationProperties.GetName(textBox), textBox, checkBox_Reset));
            }

            return result;
        }

        private static string Text(PostgreSQLUserAssistantLimitsWindow postgreSQLUserAssistantLimitsWindow, string key)
        {
            foreach (DockPanel dockPanel in postgreSQLUserAssistantLimitsWindow.StackPanel_Limits.Children.OfType<DockPanel>())
            {
                if (System.Windows.Automation.AutomationProperties.GetName(dockPanel.Children.OfType<TextBox>().Single()) == key)
                {
                    return dockPanel.Children.OfType<TextBlock>().Single().Text;
                }
            }

            return string.Empty;
        }
    }
}
