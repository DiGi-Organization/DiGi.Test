using DiGi.Node.Classes;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Windows;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The version with the sandbox state, the computer, and the Diagnostics choices of the main window.
        /// </summary>
        [Fact]
        public void NodeMainWindowParts_VersionSpecificationAndDiagnostics()
        {
            RunSta(() =>
            {
                MainWindow mainWindow = new();
                Assert.Null(ShownText(mainWindow, "TextBlock_Specification"));

                mainWindow.SetVersion("0.1.0");
                mainWindow.SetWorkerHost(true, true);
                mainWindow.SetSpecification(new FakeNodeMachine().Specification());
                Assert.Equal("Version 0.1.0 \u00b7 Sandbox OK", ShownText(mainWindow, "TextBlock_Version"));
                Assert.Equal("Fact processor \u00b7 16C/32T \u00b7 64 GB \u00b7 Fact adapter 32 GB \u00b7 Small adapter", ShownText(mainWindow, "TextBlock_Specification"));

                List<string> raised = [];
                mainWindow.LogsFolderRequested += (s, e) => raised.Add("logs");
                mainWindow.CopyDiagnosticsRequested += (s, e) => raised.Add("copy");
                mainWindow.ReportProblemRequested += (s, e) => raised.Add("report");
                Click(mainWindow, "MenuItem_LogsFolder");
                Click(mainWindow, "MenuItem_CopyDiagnostics");
                Click(mainWindow, "MenuItem_ReportProblem");
                Assert.Equal(["logs", "copy", "report"], raised);

                mainWindow.Close();
                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// The texts of the version line, the computer line and the time of an event when something is unknown.
        /// </summary>
        [Fact]
        public void NodeMainWindowParts_Texts()
        {
            Assert.Equal("Version unknown \u00b7 No sandbox check yet", DiGi.Node.UI.Query.VersionText(null, false, null));
            Assert.Equal("Version 1 \u00b7 Sandbox check failed", DiGi.Node.UI.Query.VersionText("1", true, false));
            Assert.Equal("Version 1 \u00b7 Sandbox not checked yet", DiGi.Node.UI.Query.VersionText("1", true, null));
            Assert.Null(DiGi.Node.UI.Query.SpecificationText(null));
            Assert.Equal("8 threads", DiGi.Node.UI.Query.SpecificationText(new NodeSpecification(new CpuSpecification(null, null, 8, null), null, null, null, null, null, null, null, null, null)));

            DateTimeOffset now = new(new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Local));
            Assert.Equal("today 09:14", DiGi.Node.UI.Query.EventTimeText(now.AddMinutes(-166), now));
            Assert.Equal("yesterday 12:00", DiGi.Node.UI.Query.EventTimeText(now.AddDays(-1), now));
            Assert.Equal("12 Dec 12:00", DiGi.Node.UI.Query.EventTimeText(now.AddDays(-10), now));
            Assert.Equal(string.Empty, DiGi.Node.UI.Query.EventTimeText(null, now));
        }

        /// <summary>
        /// "About this machine's data" shows every row of the table under its headings, ending with what is never collected.
        /// </summary>
        [Fact]
        public void NodeMainWindowParts_AboutData()
        {
            RunSta(() =>
            {
                List<NodeDataRow> nodeDataRows = DiGi.Node.UI.Create.NodeDataRows();
                Assert.StartsWith("Never collected:", nodeDataRows[^1].Information);
                Assert.Contains(nodeDataRows, x => x.Retention == "90 days");

                AboutDataWindow aboutDataWindow = new();
                Grid grid = Named<Grid>(aboutDataWindow, "Grid_Data");
                Assert.Equal(nodeDataRows.Count + 1, grid.RowDefinitions.Count);
                List<string> texts = [.. grid.Children.OfType<Border>().Select(x => ((TextBlock)x.Child).Text)];
                Assert.Equal(4 * grid.RowDefinitions.Count, texts.Count);
                Assert.All(nodeDataRows, x => Assert.Contains(x.Information, texts));

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// A changed processor share reaches the running job at the next look, once; without a change the job is left alone.
        /// </summary>
        [MediumFact]
        public async Task NodeMainWindowParts_ChangedCpuShareCountsForRunningJobs()
        {
            await using NodeJobHarness nodeJobHarness = new();
            (_, FakeNodeWorker fakeNodeWorker) = await nodeJobHarness.RunJobAsync();
            await nodeJobHarness.AdvanceAsync(2);
            Assert.Empty(fakeNodeWorker.CpuPercents);

            nodeJobHarness.Settings = new NodeSettingOptions(nodeJobHarness.Settings) { MaxCpuPercent = 40 };
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Equal([40], fakeNodeWorker.CpuPercents);

            nodeJobHarness.Settings = new NodeSettingOptions(nodeJobHarness.Settings) { MaxCpuPercent = 75 };
            await nodeJobHarness.AdvanceAsync(3);
            Assert.Equal([40, 75], fakeNodeWorker.CpuPercents);
        }
    }
}
