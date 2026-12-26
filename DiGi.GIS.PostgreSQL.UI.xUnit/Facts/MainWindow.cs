using DiGi.GIS.PostgreSQL.UI.Enums;
using DiGi.GIS.PostgreSQL.UI.Windows;
using System;
using System.IO;
using System.Windows;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The tray window shows the "DiGi Node" page only with an operator key, in client mode too: it needs no database.
        /// In client mode the "Server" tab takes no space.
        /// </summary>
        [Fact]
        public void MainWindow_NodePage()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DiGi.GIS.PostgreSQL.UI.Constants.FileName.NodeWebAPIClientConfigurationFile);
            byte[]? bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;

            try
            {
                Exception? exception = RunSTA(() =>
                {
                    File.Delete(path);

                    MainWindow mainWindow = new(null, null, null, Mode.Client);

                    Assert.Equal(Visibility.Collapsed, mainWindow.TabItem_Server.Visibility);
                    Assert.Equal(Visibility.Collapsed, mainWindow.TabItem_Node.Visibility);

                    mainWindow.Close();

                    File.WriteAllLines(path, ["Url=https://localhost:1/", "Key=test"]);

                    mainWindow = new(null, null, null, Mode.Client);

                    Assert.Equal("DiGi Node", mainWindow.TabItem_Node.Header);
                    Assert.Equal(Visibility.Visible, mainWindow.TabItem_Node.Visibility);
                    Assert.False(string.IsNullOrWhiteSpace(mainWindow.NodeAdminControl_Node.TextBlock_Server.Text));
                    Assert.False(mainWindow.NodeAdminControl_Node.IsBusy);

                    mainWindow.Close();
                });

                Assert.Null(exception);
            }
            finally
            {
                if (bytes is null)
                {
                    File.Delete(path);
                }
                else
                {
                    File.WriteAllBytes(path, bytes);
                }
            }
        }
    }
}
