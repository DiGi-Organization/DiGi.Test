using DiGi.Node.Admin.Classes;
using DiGi.Node.Admin.Controls;
using DiGi.Node.Admin.Windows;
using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace DiGi.Node.Admin.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Every view shows what its route returned, and the jobs view has no place for an input, a result, a log or an error message.
        /// </summary>
        [Fact]
        public void NodeAdminControl_Views()
        {
            NodeAdminHandler nodeAdminHandler = CreateNodeAdminHandler();

            Exception? exception = RunSTA_Async(async () =>
            {
                using HttpClient httpClient = CreateNodeAdminHttpClient(nodeAdminHandler);
                NodeAdminControl nodeAdminControl = new();
                nodeAdminControl.SetHttpClient(httpClient);
                await nodeAdminControl.RefreshAsync();

                Assert.Equal(["node/admin/alarms", "node/admin/jobs", "node/admin/nodes", "node/admin/packages", "node/admin/settings"], nodeAdminHandler.Requests.Select(x => x.Uri.Split('?')[0]).Order().ToList());
                Assert.All(nodeAdminHandler.Requests, x => Assert.Equal("secret", x.Key));
                Assert.Contains("node/admin/jobs?take=100", nodeAdminHandler.Requests.Select(x => x.Uri));

                Assert.Equal(2, nodeAdminControl.DataGrid_Nodes.Items.Count);
                Assert.Single(nodeAdminControl.DataGrid_Jobs.Items);
                Assert.Single(nodeAdminControl.DataGrid_Workflows.Items);
                Assert.Single(nodeAdminControl.DataGrid_Alarms.Items);
                Assert.Single(nodeAdminControl.DataGrid_Packages.Items);
                Assert.Equal(2, nodeAdminControl.DataGrid_Settings.Items.Count);
                Assert.StartsWith("Read at", nodeAdminControl.TextBlock_Status.Text);

                Assert.Equal(["Account", "Script", "Version", "Machine", "State", "Created", "Claimed", "Started", "Finished", "Error type"], nodeAdminControl.DataGrid_Jobs.Columns.Select(x => (string)x.Header).ToList());
                Assert.Equal(["Account", "Script", "Version", "Machine", "State", "Created", "Finished"], nodeAdminControl.DataGrid_Workflows.Columns.Select(x => (string)x.Header).ToList());

                Assert.False(nodeAdminControl.Button_ClearDispute.IsEnabled);
                nodeAdminControl.DataGrid_Nodes.SelectedIndex = 1;
                Assert.False(nodeAdminControl.Button_ClearDispute.IsEnabled);
                nodeAdminControl.DataGrid_Nodes.SelectedIndex = 0;
                Assert.True(nodeAdminControl.Button_ClearDispute.IsEnabled);
                Assert.Contains("\"expected\"", nodeAdminControl.TextBox_Evidence.Text);

                // The filters become the query of the next read.
                nodeAdminHandler.Requests.Clear();
                nodeAdminControl.ComboBox_State.SelectedItem = nodeAdminControl.ComboBox_State.Items.OfType<ComboBoxItem>().First(x => x.Tag is NodeJobStatus.Running);
                nodeAdminControl.ComboBox_Node.SelectedIndex = 1;
                nodeAdminControl.TextBox_Take.Text = "25";
                nodeAdminControl.ComboBox_Account.Text = "#7";
                await nodeAdminControl.RefreshAsync();

                Guid nodeId = ((NodeAdminNode)nodeAdminControl.DataGrid_Nodes.Items[0]).Id;
                Assert.Contains($"node/admin/jobs?state={(int)NodeJobStatus.Running}&nodeId={nodeId:D}&take=25", nodeAdminHandler.Requests.Select(x => x.Uri));
                Assert.Contains("node/admin/settings?userId=7", nodeAdminHandler.Requests.Select(x => x.Uri));
                Assert.Equal(1, nodeAdminControl.ComboBox_Node.SelectedIndex);
                Assert.Equal("Shown: account #7", nodeAdminControl.TextBlock_Account.Text);
            });

            Assert.Null(exception);
        }

        /// <summary>
        /// Each action asks for a reason and sends it to its route; without a reason nothing is sent.
        /// </summary>
        [Fact]
        public void NodeAdminControl_Actions()
        {
            NodeAdminHandler nodeAdminHandler = CreateNodeAdminHandler();
            List<(string Title, string Message)> prompts = [];
            string? reason = null;

            Exception? exception = RunSTA_Async(async () =>
            {
                using HttpClient httpClient = CreateNodeAdminHttpClient(nodeAdminHandler);
                NodeAdminControl nodeAdminControl = new()
                {
                    ReasonPrompt = (title, message) =>
                    {
                        prompts.Add((title, message));
                        return reason;
                    }
                };
                nodeAdminControl.SetHttpClient(httpClient);
                await nodeAdminControl.RefreshAsync();

                nodeAdminControl.DataGrid_Nodes.SelectedIndex = 0;
                nodeAdminControl.DataGrid_Packages.SelectedIndex = 0;
                nodeAdminControl.DataGrid_Settings.SelectedIndex = 0;
                nodeAdminControl.TextBox_Value.Text = "4";

                NodeAdminNode nodeAdminNode = (NodeAdminNode)nodeAdminControl.DataGrid_Nodes.SelectedItem;
                NodeAdminPackage nodeAdminPackage = (NodeAdminPackage)nodeAdminControl.DataGrid_Packages.SelectedItem;

                (Button Button, string Uri)[] actions =
                [
                    (nodeAdminControl.Button_ClearDispute, $"node/admin/nodes/{nodeAdminNode.Id:D}/dispute/clear"),
                    (nodeAdminControl.Button_Disconnect, "node/admin/accounts/7/disconnect"),
                    (nodeAdminControl.Button_Withdraw, $"node/admin/packages/{nodeAdminPackage.Id:D}/disable"),
                    (nodeAdminControl.Button_Stop_Package, $"node/admin/packages/{nodeAdminPackage.Id:D}/stop"),
                    (nodeAdminControl.Button_Stop, "node/admin/stop"),
                    (nodeAdminControl.Button_Resume, "node/admin/resume"),
                    (nodeAdminControl.Button_Set, "node/admin/settings"),
                    (nodeAdminControl.Button_Reset, "node/admin/settings"),
                ];

                foreach ((Button button, string uri) in actions)
                {
                    Assert.True(button.IsEnabled, uri);

                    // Given up, and confirmed with nothing but spaces: neither is sent.
                    foreach (string? reason_Refused in new string?[] { null, "   " })
                    {
                        reason = reason_Refused;
                        await ClickAsync(nodeAdminControl, button);
                    }

                    Assert.Empty(nodeAdminHandler.Posts);

                    reason = " because ";
                    await ClickAsync(nodeAdminControl, button);

                    (HttpMethod HttpMethod, string Uri, string? Key, string? Body) post = Assert.Single(nodeAdminHandler.Posts);
                    Assert.Equal(uri, post.Uri);
                    Assert.Equal("secret", post.Key);
                    Assert.Equal("because", (string?)JsonNode.Parse(post.Body!)!["Reason"]);

                    nodeAdminHandler.Requests.Clear();
                }

                Assert.Equal(actions.Length * 3, prompts.Count);
                Assert.All(prompts, x => Assert.False(string.IsNullOrWhiteSpace(x.Message)));

                // Without an account shown there is no action for one.
                Assert.False(nodeAdminControl.Button_Set_Account.IsEnabled);

                nodeAdminControl.ComboBox_Account.Text = "7";
                await nodeAdminControl.RefreshAsync();

                // A setting of the platform only offers no account.
                nodeAdminControl.DataGrid_Settings.SelectedIndex = 1;
                Assert.False(nodeAdminControl.Button_Set_Account.IsEnabled);
                Assert.False(nodeAdminControl.Button_Reset_Account.IsEnabled);

                nodeAdminControl.DataGrid_Settings.SelectedIndex = 0;
                NodeAdminSettingRow nodeAdminSettingRow = (NodeAdminSettingRow)nodeAdminControl.DataGrid_Settings.SelectedItem;

                nodeAdminHandler.Requests.Clear();
                nodeAdminControl.TextBox_Value.Text = "4";
                await ClickAsync(nodeAdminControl, nodeAdminControl.Button_Set_Account);
                JsonNode body_Set = JsonNode.Parse(Assert.Single(nodeAdminHandler.Posts).Body!)!;
                Assert.Equal(nodeAdminSettingRow.Key, (string?)body_Set["Key"]);
                Assert.Equal(7, (int?)body_Set["UserId"]);
                Assert.Equal(4, (long?)body_Set["Value"]);

                nodeAdminHandler.Requests.Clear();
                await ClickAsync(nodeAdminControl, nodeAdminControl.Button_Reset_Account);
                JsonNode body_Reset = JsonNode.Parse(Assert.Single(nodeAdminHandler.Posts).Body!)!;
                Assert.Equal(7, (int?)body_Reset["UserId"]);
                Assert.Null(body_Reset["Value"]);

                // Not a whole number: nothing is asked and nothing is sent.
                nodeAdminHandler.Requests.Clear();
                prompts.Clear();
                nodeAdminControl.TextBox_Value.Text = "4.5";
                await ClickAsync(nodeAdminControl, nodeAdminControl.Button_Set);
                Assert.Empty(prompts);
                Assert.Empty(nodeAdminHandler.Requests);

                // What the server refuses is shown as it says it.
                nodeAdminHandler.Answers["node/admin/settings"] = (HttpStatusCode.BadRequest, Core.Convert.ToSystem_String(new NodeErrorResult("outOfRange", "The range is 1 to 5."))!);
                nodeAdminControl.TextBox_Value.Text = "900";
                await ClickAsync(nodeAdminControl, nodeAdminControl.Button_Set);
                Assert.Contains("The range is 1 to 5. (400)", nodeAdminControl.TextBlock_Status.Text);
            });

            Assert.Null(exception);
        }

        /// <summary>
        /// A read that failed says why; a page without a connection sends nothing and names the file that sets it up.
        /// </summary>
        [Fact]
        public void NodeAdminControl_Failures()
        {
            NodeAdminHandler nodeAdminHandler = new();

            Exception? exception = RunSTA_Async(async () =>
            {
                using HttpClient httpClient = CreateNodeAdminHttpClient(nodeAdminHandler);
                NodeAdminControl nodeAdminControl = new();

                nodeAdminControl.SetHttpClient(null);
                await nodeAdminControl.RefreshAsync();
                Assert.Contains(Constants.FileName.NodeWebAPIClientConfigurationFile, nodeAdminControl.TextBlock_Status.Text);
                Assert.Empty(nodeAdminHandler.Requests);

                nodeAdminControl.SetHttpClient(httpClient);
                await nodeAdminControl.RefreshAsync();
                Assert.Contains("Machines, Jobs, Packages, Alarms, Settings: The server does not have this route (404).", nodeAdminControl.TextBlock_Status.Text);

                nodeAdminHandler.Unreachable = true;
                await nodeAdminControl.RefreshAsync();
                Assert.Contains("The server gave no answer", nodeAdminControl.TextBlock_Status.Text);
                Assert.False(nodeAdminControl.IsBusy);

                // The page of a proxy under a success status is an answer that cannot be read, not a crash.
                nodeAdminHandler.Unreachable = false;
                nodeAdminHandler.Answers["node/admin/nodes"] = (HttpStatusCode.OK, "<html>Sign in</html>");
                await nodeAdminControl.RefreshAsync();
                Assert.Contains("Machines: The answer of the server could not be read.", nodeAdminControl.TextBlock_Status.Text);
                Assert.Empty(nodeAdminControl.DataGrid_Nodes.Items);

                // The window closed, and its client with it, while the page was still working.
                httpClient.Dispose();
                await nodeAdminControl.RefreshAsync();
                Assert.Contains("The server gave no answer", nodeAdminControl.TextBlock_Status.Text);
            });

            Assert.Null(exception);
        }

        /// <summary>
        /// The list of scripts shows each limit in MiB and, only where runs were measured, the peak and how many runs it is from: a package without a measured run shows nothing there, not 0.
        /// </summary>
        [Fact]
        public void NodeAdminControl_PackageMemory()
        {
            NodeAdminHandler nodeAdminHandler = CreateNodeAdminHandler();
            DateTimeOffset dateTimeOffset = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
            nodeAdminHandler.Answers["node/admin/packages"] = (HttpStatusCode.OK, Core.Convert.ToSystem_String(new NodeAdminPackagesResult([
                new NodeAdminPackage(Guid.NewGuid(), "gis.solar", "1.2.0", new string('a', 64), PackageTrust.System, null, dateTimeOffset, null, null, 4096, 3100, 12),
                new NodeAdminPackage(Guid.NewGuid(), "own.script", "0.1.0", new string('b', 64), PackageTrust.User, new NodeUser(7, "owner@node.test"), dateTimeOffset, null, null, 2048)]))!);

            Exception? exception = RunSTA_Async(async () =>
            {
                using HttpClient httpClient = CreateNodeAdminHttpClient(nodeAdminHandler);
                NodeAdminControl nodeAdminControl = new();
                nodeAdminControl.SetHttpClient(httpClient);
                await nodeAdminControl.RefreshAsync();

                // The cells exist only once the tab with the list is laid out.
                nodeAdminControl.TabControl_Views.SelectedItem = nodeAdminControl.TabItem_Packages;
                nodeAdminControl.Measure(new System.Windows.Size(1600, 600));
                nodeAdminControl.Arrange(new System.Windows.Rect(0, 0, 1600, 600));
                nodeAdminControl.UpdateLayout();

                DataGrid dataGrid = nodeAdminControl.DataGrid_Packages;
                List<string> Texts(string header)
                {
                    DataGridColumn dataGridColumn = dataGrid.Columns.Single(x => (string)x.Header == header);
                    return dataGrid.Items.Cast<object>().Select(x => ((TextBlock)dataGridColumn.GetCellContent(x)).Text).ToList();
                }

                Assert.Equal(["4096", "2048"], Texts("Memory limit (MiB)"));
                Assert.Equal(["3100", ""], Texts("Memory used, p95 (MiB)"));
                Assert.Equal(["12", ""], Texts("Measured runs"));
            });

            Assert.Null(exception);
        }

        /// <summary>
        /// The confirmation cannot be accepted until a reason is typed.
        /// </summary>
        [Fact]
        public void NodeAdminReasonWindow_OkNeedsReason()
        {
            Exception? exception = RunSTA(() =>
            {
                NodeAdminReasonWindow nodeAdminReasonWindow = new("Stop now, everything", "Every running job ends.");
                Assert.False(nodeAdminReasonWindow.Button_OK.IsEnabled);

                nodeAdminReasonWindow.TextBox_Reason.Text = "   ";
                Assert.False(nodeAdminReasonWindow.Button_OK.IsEnabled);

                nodeAdminReasonWindow.TextBox_Reason.Text = " a bad release ";
                Assert.True(nodeAdminReasonWindow.Button_OK.IsEnabled);
                Assert.Equal("a bad release", nodeAdminReasonWindow.Reason);
                Assert.Equal(500, nodeAdminReasonWindow.TextBox_Reason.MaxLength);
            });

            Assert.Null(exception);
        }

        private static async Task ClickAsync(NodeAdminControl nodeAdminControl, Button button)
        {
            button.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));

            while (nodeAdminControl.IsBusy)
            {
                await Task.Delay(10);
            }
        }

        private static HttpClient CreateNodeAdminHttpClient(NodeAdminHandler nodeAdminHandler)
        {
            return Create.HttpClient_NodeAdmin(new NodeAdminClientConfigurationFile() { Url = "https://node.test/", Key = "secret" }, nodeAdminHandler)!;
        }

        private static NodeAdminHandler CreateNodeAdminHandler()
        {
            DateTimeOffset dateTimeOffset = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
            Guid nodeId = Guid.NewGuid();
            NodeUser nodeUser = new(7, "owner@node.test");

            NodeAdminHandler result = new();

            void Answer(string uri, Core.Interfaces.ISerializableObject serializableObject)
            {
                result.Answers[uri] = (HttpStatusCode.OK, Core.Convert.ToSystem_String(serializableObject)!);
            }

            Answer("node/admin/nodes", new NodeAdminNodesResult([
                new NodeAdminNode(nodeId, "Workstation", [nodeUser], NodeStatus.Unavailable, "1.0.0", dateTimeOffset, dateTimeOffset, Guid.NewGuid(), "{\"expected\":1,\"got\":2}"),
                new NodeAdminNode(Guid.NewGuid(), "Laptop", [nodeUser], NodeStatus.Available, "1.0.0", dateTimeOffset, null, null, null)]));

            Answer("node/admin/jobs", new NodeAdminJobsResult(
                [new NodeAdminJob(Guid.NewGuid(), 7, "owner@node.test", "gis.solar", "1.2.0", nodeId, "Workstation", NodeJobStatus.Failed, NodeJobReason.Undefined, "System.InvalidOperationException", dateTimeOffset, dateTimeOffset, dateTimeOffset, dateTimeOffset, null)],
                [new NodeAdminWorkflow(Guid.NewGuid(), 7, "owner@node.test", "solar", "1.2.0", nodeId, "Workstation", NodeWorkflowStatus.Running, NodeJobReason.Undefined, dateTimeOffset, null)]));

            Answer("node/admin/alarms", new NodeAlarmsResult([new NodeAlarm("sweep.stalled", NodeEventSeverity.Warning, dateTimeOffset, null, "{}")]));

            Answer("node/admin/packages", new NodeAdminPackagesResult([new NodeAdminPackage(Guid.NewGuid(), "gis.solar", "1.2.0", new string('a', 64), PackageTrust.System, null, dateTimeOffset, null, null)]));

            Answer("node/admin/settings", new NodeSettingsResult(
                [
                    new NodeSettingResult("later.perAccount", 3, NodeSettingSource.Platform, 3, 3, null, null, 2, 1, 5, null, false, "A limit per account", "items", [NodeSettingSource.Platform, NodeSettingSource.Account]),
                    new NodeSettingResult("later.everybody", 2, NodeSettingSource.Undefined, 2, null, null, null, 2, 1, 5, null, false, "A limit for everybody", "days", [NodeSettingSource.Platform]),
                ],
                []));

            // The actions answer with what they changed; the answers above that share a route serve the reads and the settings.
            foreach (string uri in new[] { $"node/admin/nodes/{nodeId:D}/dispute/clear", "node/admin/accounts/7/disconnect", "node/admin/stop", "node/admin/resume" })
            {
                Answer(uri, new NodeAdminActionResult(1, 2));
            }

            return result;
        }

        private static Exception? RunSTA(Action action)
        {
            Exception? exception = null;

            Thread thread = new(() =>
            {
                try
                {
                    action();
                }
                catch (Exception exception_Temp)
                {
                    exception = exception_Temp;
                }
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            return exception;
        }

        private static Exception? RunSTA_Async(Func<Task> func)
        {
            return RunSTA(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                DispatcherFrame dispatcherFrame = new();
                Task task = func();
                task.ContinueWith(x => dispatcherFrame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
                Dispatcher.PushFrame(dispatcherFrame);

                task.GetAwaiter().GetResult();
            });
        }
    }
}
