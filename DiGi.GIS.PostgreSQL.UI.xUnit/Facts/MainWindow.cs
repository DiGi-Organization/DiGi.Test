using DiGi.GIS.PostgreSQL.UI.Enums;
using DiGi.GIS.PostgreSQL.UI.Windows;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The main window opens with its pages Client and Server, and shows Server only on a machine that serves; the application loads no assembly of another product that a clone of the public repositories does not have.
        /// </summary>
        [Fact]
        public void MainWindow_Pages()
        {
            Exception? exception = RunSTA(() =>
            {
                MainWindow mainWindow = new(null, null, null, Mode.ServerAndClient);
                Assert.Equal(["Client", "Server"], Headers(mainWindow));
                mainWindow.Close();

                MainWindow mainWindow_Client = new(null, null, null, Mode.Client);
                Assert.Equal(["Client"], Headers(mainWindow_Client));
                mainWindow_Client.Close();
            });

            Assert.Null(exception);
            Assert.DoesNotContain(typeof(MainWindow).Assembly.GetReferencedAssemblies(), x => x.Name!.StartsWith("DiGi.Node", StringComparison.Ordinal));

            static string[] Headers(MainWindow mainWindow)
            {
                TabControl tabControl = Assert.IsType<TabControl>(mainWindow.TabItem_Client.Parent);
                return [.. tabControl.Items.OfType<TabItem>().Where(x => x.Visibility == Visibility.Visible).Select(x => (string)x.Header)];
            }
        }
    }
}
