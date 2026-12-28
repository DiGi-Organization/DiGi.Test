using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the version of the agreement is read from its version line only, and that a draft and the final text differ.
        /// </summary>
        /// <param name="text">The agreement.</param>
        /// <param name="expected">The expected version.</param>
        [Theory]
        [InlineData("# Agreement\n\nVersion 1.0, 1 January 2027\n\nText", "1.0")]
        [InlineData("# Agreement\r\n\r\nVersion 1.0, 1 January 2027\r\n", "1.0")]
        [InlineData("Version [1.0], [date]", "[1.0]")]
        [InlineData("Text about Version 1.0, and more", null)]
        [InlineData("Version 1.0", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void NodeLicence_EulaVersion(string? text, string? expected)
        {
            Assert.Equal(expected, DiGi.Node.UI.Query.EulaVersion(text));
        }

        /// <summary>
        /// Verifies that the program holds both texts, that the agreement has a version, and that the notices of the .NET runtime follow when they are beside the program.
        /// </summary>
        [Fact]
        public void NodeLicence_TextsAreInTheProgram()
        {
            string? text = DiGi.Node.UI.Query.EulaText();
            Assert.StartsWith("# DiGi Node End User Licence Agreement", text, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(DiGi.Node.UI.Query.EulaVersion(text)));
            Assert.Null(DiGi.Node.UI.Query.ResourceText("Missing.md"));

            string directoryPath = NewNodeDirectory();
            try
            {
                string? text_Notice = DiGi.Node.UI.Query.NoticeText(directoryPath);
                Assert.StartsWith("# Third-party components of DiGi Node", text_Notice, StringComparison.Ordinal);
                Assert.DoesNotContain("License notice of a test", text_Notice, StringComparison.Ordinal);

                File.WriteAllText(Path.Combine(directoryPath, FileName.RuntimeNotice), "License notice of a test");
                Assert.Contains("License notice of a test", DiGi.Node.UI.Query.NoticeText(directoryPath), StringComparison.Ordinal);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// Verifies that an accepted version is remembered over a restart, so the question comes once for each version, and never counts for a program without a version.
        /// </summary>
        [Fact]
        public void NodeLicence_AskedOncePerVersion()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string path = Path.Combine(directoryPath, FileName.State);
                NodeTrayData nodeTrayData = DiGi.Node.UI.Create.NodeTrayData(path);
                Assert.False(nodeTrayData.IsEulaAccepted("1.0"));
                Assert.False(nodeTrayData.IsEulaAccepted(null));

                Assert.True(DiGi.Node.UI.Modify.Write(new NodeTrayData(true, "problems@example.test", "0.2.0", "0.1.9", "1.0"), path));
                nodeTrayData = DiGi.Node.UI.Create.NodeTrayData(path);
                Assert.True(nodeTrayData.IsEulaAccepted("1.0"));
                Assert.True(new NodeTrayData(nodeTrayData).IsEulaAccepted("1.0"));
                Assert.False(nodeTrayData.IsEulaAccepted("1.1"));
                Assert.False(nodeTrayData.IsEulaAccepted(string.Empty));

                DiGi.Core.xUnit.Query.SerializationCheck(nodeTrayData);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// Verifies that a pairing without the accepted agreement ends before anything happens: no request, no key and no change of identity.json. With it the pairing goes on to the server.
        /// </summary>
        [Fact]
        public async Task NodeLicence_NoPairingWithoutAcceptance()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string path = Path.Combine(directoryPath, FileName.Identity);
                File.WriteAllText(path, "as it was");

                int count = 0;
                using HttpClient httpClient = new(new CountingHandler(() => count++)) { BaseAddress = new Uri("https://node.example.test/") };
                MemoryNodeKeyStore memoryNodeKeyStore = new();
                bool isAccepted = false;
                NodePairingFlow nodePairingFlow = new(memoryNodeKeyStore, new NodeWebAPIClient(httpClient, "0.1.0"), path, isEulaAccepted: () => isAccepted);

                NodePairingFlowResult nodePairingFlowResult = await nodePairingFlow.PairAsync("xunit");
                Assert.NotEqual(NodePairingStatus.Paired, nodePairingFlowResult.Status);
                Assert.Equal("The licence agreement was not accepted.", nodePairingFlowResult.Message);
                Assert.Equal(0, count);
                Assert.Empty(memoryNodeKeyStore.Names);
                Assert.Equal("as it was", File.ReadAllText(path));

                isAccepted = true;
                nodePairingFlowResult = await nodePairingFlow.PairAsync("xunit");
                Assert.NotEqual(NodePairingStatus.Paired, nodePairingFlowResult.Status);
                Assert.True(count > 0);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// Verifies that the window shows every word of both texts, asks only as a question, and that only its Accept button accepts.
        /// </summary>
        [Fact]
        public void NodeLicence_Window()
        {
            RunSta(() =>
            {
                LicenceWindow licenceWindow = new(true);
                double width = licenceWindow.Width - FrameWidth;
                double height = licenceWindow.Height - FrameHeight;
                AssertLaidOut(licenceWindow, width, height, "TextBlock_Question", "TabControl_Texts", "Button_Accept", "Button_Close");
                AssertLaidOut(licenceWindow, licenceWindow.MinWidth - FrameWidth, licenceWindow.MinHeight - FrameHeight, "TextBlock_Question", "Button_Accept", "Button_Close");

                AssertWords(DiGi.Node.UI.Query.EulaText(), Named<FlowDocumentScrollViewer>(licenceWindow, "FlowDocumentScrollViewer_Eula").Document);
                AssertWords(DiGi.Node.UI.Query.NoticeText(), Named<FlowDocumentScrollViewer>(licenceWindow, "FlowDocumentScrollViewer_Notice").Document);

                Button button = Named<Button>(licenceWindow, "Button_Accept");
                Assert.False(button.IsDefault);
                Assert.False(licenceWindow.IsAccepted);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(licenceWindow.IsAccepted);

                LicenceWindow licenceWindow_Closed = new(true);
                licenceWindow_Closed.Close();
                Assert.False(licenceWindow_Closed.IsAccepted);

                LicenceWindow licenceWindow_Read = new(false);
                AssertLaidOut(licenceWindow_Read, width, height, "TabControl_Texts", "Button_Close");
                Assert.Equal(Visibility.Collapsed, Named<Button>(licenceWindow_Read, "Button_Accept").Visibility);
                Assert.Equal(Visibility.Collapsed, Named<TextBlock>(licenceWindow_Read, "TextBlock_Question").Visibility);

                return Task.CompletedTask;
            });

            // Compared without the marks of Markdown and without the address of a link, of which only the text is shown.
            static void AssertWords(string? text, FlowDocument flowDocument)
            {
                Assert.NotNull(text);
                string text_Expected = Regex.Replace(text, @"\[([^\[\]]+)\]\([^()\s]*\)", "$1");
                text_Expected = Regex.Replace(text_Expected, @"(?m)^```$|^\|[-|]+\|\r?$|^#+ |^> ?|^- ", string.Empty);
                Assert.Equal(Letters(text_Expected), Letters(new TextRange(flowDocument.ContentStart, flowDocument.ContentEnd).Text));
            }

            static string Letters(string text) => string.Concat(text.Where(x => !char.IsWhiteSpace(x) && x is not ('*' or '`' or '|' or '\u2022')));
        }

        /// <summary>
        /// Verifies that the published program holds the agreement and the notices, that both are the ones inside the program, and that the notices name every library of the program.
        /// </summary>
        [Fact]
        public void NodeLicence_PublishedProgram()
        {
            string directory = PublishedPath;
            Assert.Equal(DiGi.Node.UI.Query.EulaText(), File.ReadAllText(Path.Combine(directory, ResourceName.Eula)), ignoreLineEndingDifferences: true);
            string text = File.ReadAllText(Path.Combine(directory, ResourceName.Notice));
            Assert.Equal(DiGi.Node.UI.Query.ResourceText(ResourceName.Notice), text, ignoreLineEndingDifferences: true);
            Assert.Contains("License notice", File.ReadAllText(Path.Combine(directory, FileName.RuntimeNotice)), StringComparison.OrdinalIgnoreCase);

            // The library each file belongs to.
            Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.GetFiles(directory, "*.deps.json"))
            {
                foreach (KeyValuePair<string, JsonNode?> target in JsonNode.Parse(File.ReadAllText(path))!["targets"]!.AsObject())
                {
                    foreach (KeyValuePair<string, JsonNode?> library in target.Value!.AsObject())
                    {
                        foreach (string kind in new[] { "runtime", "native" })
                        {
                            foreach (KeyValuePair<string, JsonNode?> file in library.Value![kind] as JsonObject ?? [])
                            {
                                names[Path.GetFileName(file.Key)] = library.Key.Split('/')[0].Replace("runtimepack.", string.Empty, StringComparison.Ordinal);
                            }
                        }
                    }
                }
            }

            string[] fileNames = [.. Directory.GetFiles(directory, "*.dll").Select(x => Path.GetFileName(x))];
            Assert.True(fileNames.Length > 200, $"{fileNames.Length} files");
            foreach (string fileName in fileNames)
            {
                // The parts of the program itself, which no deps.json gives to a library.
                if (fileName is "DiGi.Node.UI.dll" or "DiGi.Node.Worker.dll" or FileName.Canary)
                {
                    continue;
                }

                Assert.True(names.TryGetValue(fileName, out string? name), fileName + " belongs to no library.");
                Assert.True(Regex.IsMatch(text, @"(?<![\w.])" + Regex.Escape(name) + @"(?![\w]|\.\w)"), $"{fileName} of {name} is not in the notices.");
            }

            // Nothing of the licence the program had before 2026-12-28 (D160).
            Assert.DoesNotContain(Directory.GetFiles(directory), x => new[] { ".md", ".txt" }.Contains(Path.GetExtension(x)) && File.ReadAllText(x).Contains("GNU GENERAL PUBLIC LICENSE", StringComparison.Ordinal));
        }

        private sealed class CountingHandler(Action action) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                action();
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
            }
        }
    }
}
