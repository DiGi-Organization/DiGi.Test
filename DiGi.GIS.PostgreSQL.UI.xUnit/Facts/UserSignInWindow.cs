using DiGi.GIS.PostgreSQL.UI.Windows;
using DiGi.UI.WPF.Controls;
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the remembered sign-in email: <see cref="Modify.WriteLastUserEmail"/> creates the missing folder and writes the trimmed email, <see cref="Query.LastUserEmail"/> reads it back, a later write replaces it, a blank email writes nothing and leaves the remembered one in place, and a missing file reads as null. The file holds the email key alone - no password.
        /// <para>The default path is in the local application data folder of the Windows user, under <c>DiGi\DiGi.GIS.PostgreSQL.UI</c>, and is never written by this fact.</para>
        /// </summary>
        [Fact]
        public void UserSignInWindow_LastUserEmail()
        {
            string? path_UserSignInFile = Query.UserSignInFilePath();
            Assert.NotNull(path_UserSignInFile);
            Assert.EndsWith(Path.Combine("DiGi", "DiGi.GIS.PostgreSQL.UI", Constants.FileName.UserSignInFile), path_UserSignInFile);
            Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), path_UserSignInFile);

            string? directory_Reports = Core.xUnit.Query.ReportsDirectory(Assembly.GetExecutingAssembly());
            Assert.NotNull(directory_Reports);

            string directory = Path.Combine(directory_Reports!, nameof(UserSignInWindow_LastUserEmail), Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, Constants.FileName.UserSignInFile);
            try
            {
                Assert.Null(Query.LastUserEmail(path));

                Assert.True(Modify.WriteLastUserEmail("  xunit@example.com ", path));
                Assert.Equal("xunit@example.com", Query.LastUserEmail(path));
                Assert.Single(File.ReadAllLines(path));

                Assert.True(Modify.WriteLastUserEmail("xunit.2@example.com", path));
                Assert.Equal("xunit.2@example.com", Query.LastUserEmail(path));

                Assert.False(Modify.WriteLastUserEmail(" ", path));
                Assert.False(Modify.WriteLastUserEmail(null, path));
                Assert.Equal("xunit.2@example.com", Query.LastUserEmail(path));
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }
        }

        /// <summary>
        /// Verifies where typing starts once <see cref="UserSignInWindow"/> has loaded: with no remembered email the focus is in the text box of the email control and the email is empty; with a remembered email the email control shows it and the focus is in the password box.
        /// <para>The window is shown off-screen without activation (never <c>ShowDialog</c>), so the logical focus of the window is asserted - the element the keyboard focus goes to once the window is activated.</para>
        /// </summary>
        [Fact]
        public void UserSignInWindow_InitialFocus()
        {
            Exception? exception = null;
            object? focusedElement_NoEmail = null;
            bool isInEmail_NoEmail = false;
            string? email_NoEmail = "unset";
            object? focusedElement_Email = null;
            string? email_Email = null;

            Thread thread = new(() =>
            {
                try
                {
                    (focusedElement_NoEmail, isInEmail_NoEmail, email_NoEmail) = InitialFocus(null);
                    (focusedElement_Email, _, email_Email) = InitialFocus("xunit@example.com");
                }
                catch (Exception exception_Thread)
                {
                    exception = exception_Thread;
                }
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            Assert.Null(exception);

            Assert.IsType<TextBox>(focusedElement_NoEmail);
            Assert.True(isInEmail_NoEmail);
            Assert.True(string.IsNullOrEmpty(email_NoEmail));

            Assert.IsType<PasswordBox>(focusedElement_Email);
            Assert.Equal("xunit@example.com", email_Email);

            static (object? FocusedElement, bool IsInEmail, string? Email) InitialFocus(string? email)
            {
                UserSignInWindow userSignInWindow = new(email)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };

                try
                {
                    userSignInWindow.Show();

                    DispatcherFrame dispatcherFrame = new();
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => dispatcherFrame.Continue = false));
                    Dispatcher.PushFrame(dispatcherFrame);

                    TextBoxControl textBoxControl = (TextBoxControl)userSignInWindow.FindName("TextBoxControl_Email")!;
                    IInputElement? inputElement = FocusManager.GetFocusedElement(userSignInWindow);

                    bool isInEmail = false;
                    for (DependencyObject? dependencyObject = inputElement as DependencyObject; dependencyObject is not null; dependencyObject = VisualTreeHelper.GetParent(dependencyObject))
                    {
                        if (dependencyObject == textBoxControl)
                        {
                            isInEmail = true;
                            break;
                        }
                    }

                    return (inputElement, isInEmail, textBoxControl.Value);
                }
                finally
                {
                    userSignInWindow.Close();
                }
            }
        }
    }
}
