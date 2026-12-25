using DiGi.GIS.PostgreSQL.UI.Enums;
using DiGi.GIS.PostgreSQL.UI.Windows;
using System;
using System.Windows;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The tray window has the "DiGi Node" page in client mode too: it needs no database, only the operator key.
        /// </summary>
        [Fact]
        public void MainWindow_NodePage()
        {
            Exception? exception = RunSTA(() =>
            {
                MainWindow mainWindow = new(null, null, null, Mode.Client);

                Assert.Equal("DiGi Node", mainWindow.TabItem_Node.Header);
                Assert.Equal(Visibility.Visible, mainWindow.TabItem_Node.Visibility);
                Assert.False(string.IsNullOrWhiteSpace(mainWindow.NodeAdminControl_Node.TextBlock_Server.Text));
                Assert.False(mainWindow.NodeAdminControl_Node.IsBusy);

                mainWindow.Close();
            });

            Assert.Null(exception);
        }
    }
}
