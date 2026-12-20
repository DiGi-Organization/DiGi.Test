using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.UI.Classes;
using DiGi.GIS.PostgreSQL.UI.Enums;
using DiGi.GIS.PostgreSQL.UI.Windows;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies what the window of <c>Set a new password</c> offers: the accounts it was given, each as a choice carrying its address, and the access-token option <b>ticked by default</b> - setting a password ends the account's tokens unless the operator unticks it (21 §5 point 6) - and it can be unticked. The password rules are not repeated here: they live in the one function the task applies.
        /// </summary>
        [Fact]
        public void PostgreSQLUserSetPasswordWindow_EndAccessTokens()
        {
            Exception? exception = RunSTA(() =>
            {
                PostgreSQLUserSetPasswordOptionsWindow postgreSQLUserSetPasswordOptionsWindow = new(["a@example.com", "b@example.com"]);

                Assert.Equal(2, postgreSQLUserSetPasswordOptionsWindow.ComboBox_Account.Items.Count);
                Assert.Equal("a@example.com", postgreSQLUserSetPasswordOptionsWindow.ComboBox_Account.SelectedItem is ComboBoxItem comboBoxItem ? comboBoxItem.Tag as string : null);

                // Ticked on opening, and the operator can untick it.
                Assert.True(postgreSQLUserSetPasswordOptionsWindow.CheckBox_EndAccessTokens.IsChecked == true);
                postgreSQLUserSetPasswordOptionsWindow.CheckBox_EndAccessTokens.IsChecked = false;
                Assert.False(postgreSQLUserSetPasswordOptionsWindow.CheckBox_EndAccessTokens.IsChecked == true);

                // Nothing was decided before OK: no account and no password exist yet.
                Assert.Null(postgreSQLUserSetPasswordOptionsWindow.Email);
                Assert.Null(postgreSQLUserSetPasswordOptionsWindow.Password);
            });

            Assert.Null(exception);
        }

        /// <summary>
        /// Verifies that <c>Set a new password</c> is offered on the server tab where a user database is named, and nowhere else - beside <c>Create user</c>, which is the task it is built like.
        /// </summary>
        [Fact]
        public void VisualBackgroundTasks_UIPostgreSQLUserSetPasswordTask()
        {
            DiGi.User.PostgreSQL.Classes.UserPostgreSQLConverterManager userPostgreSQLConverterManager = new();
            Assert.True(userPostgreSQLConverterManager.Add(new DiGi.User.PostgreSQL.Classes.UserPostgreSQLConverter(new DiGi.PostgreSQL.Classes.ConnectionData("localhost", "test-mock-user", "test-mock-password", "user", 5432))));

            Assert.True(IsOffered(userPostgreSQLConverterManager, Mode.Server));
            Assert.False(IsOffered(userPostgreSQLConverterManager, Mode.Client));
            Assert.False(IsOffered(new DiGi.User.PostgreSQL.Classes.UserPostgreSQLConverterManager(), Mode.Server));
            Assert.False(IsOffered(null, Mode.Server));

            static bool IsOffered(DiGi.User.PostgreSQL.Classes.UserPostgreSQLConverterManager? userPostgreSQLConverterManager, Mode mode)
            {
                List<DiGi.UI.WPF.Interfaces.IVisualBackgroundTask>? visualBackgroundTasks = Create.VisualBackgroundTasks(new GISPostgreSQLConverterManager(), userPostgreSQLConverterManager, null, mode);
                Assert.NotNull(visualBackgroundTasks);
                return visualBackgroundTasks.Any(x => x.TypeName == typeof(UIPostgreSQLUserSetPasswordTask).Name);
            }
        }
    }
}
