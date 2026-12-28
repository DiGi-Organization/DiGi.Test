using DiGi.Node.Admin.Controls;
using DiGi.Node.Admin.Windows;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Windows.Controls;

namespace DiGi.Node.Admin.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The window opens without a connection file and says what is missing; with a client it names the server, and the client ends with the window.
        /// </summary>
        [Fact]
        public void MainWindow()
        {
            Exception? exception = RunSTA(() =>
            {
                MainWindow mainWindow_Empty = new(null);
                Assert.Contains(Constants.FileName.NodeWebAPIClientConfigurationFile, Text(mainWindow_Empty, "TextBlock_Status"), StringComparison.Ordinal);
                mainWindow_Empty.Close();

                HttpClient httpClient = CreateNodeAdminHttpClient(CreateNodeAdminHandler());
                MainWindow mainWindow = new(httpClient);
                Assert.Equal("Server: https://node.test/", Text(mainWindow, "TextBlock_Server"));
                mainWindow.Close();
                Assert.Throws<ObjectDisposedException>(() => httpClient.CancelPendingRequests());
            });

            Assert.Null(exception);

            static string Text(MainWindow mainWindow, string name)
            {
                NodeAdminControl nodeAdminControl = Assert.IsType<NodeAdminControl>(mainWindow.Content);
                return Assert.IsType<TextBlock>(nodeAdminControl.FindName(name)).Text;
            }
        }

        /// <summary>
        /// The operator program is no part of what users get: neither the program nor its connection file is in the published folder, and neither is beside the tray.
        /// </summary>
        [Fact]
        public void NodeAdmin_IsNotInThePublishedProgram()
        {
            string directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Node.UI"));
            Assert.True(File.Exists(Path.Combine(directory, "bin", "Admin", "DiGi.Node.Admin.dll")));

            string directory_Publish = Path.Combine(directory, "publish");
            Assert.True(File.Exists(Path.Combine(directory_Publish, "DiGi.Node.UI.exe")), "The published program is missing. Run DiGi.Node/Scripts/PublishNode.ps1 first.");

            string[] fileNames = [.. Directory.GetFiles(directory_Publish, "*", SearchOption.AllDirectories).Concat(Directory.GetFiles(Path.Combine(directory, "bin"))).Select(x => Path.GetFileName(x))];
            Assert.DoesNotContain(fileNames, x => x.StartsWith("DiGi.Node.Admin", StringComparison.OrdinalIgnoreCase) || x.EndsWith(".conf", StringComparison.OrdinalIgnoreCase));
        }
    }
}
