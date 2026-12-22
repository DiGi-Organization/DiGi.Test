using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using DiGi.Node.UI.Windows;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // Values that look like secrets; none of them is one.
        private static readonly string[] FakeSecrets =
        [
            "digi_node_AAAA1111.bbbb-2222_cccc",
            "digi_job_DDDD3333+eeee/4444=",
            "DIGI_PAT_FFFF5555",
            "gggg6666.hhhh7777",
            "eyJhbGciOiJGQUNUIn0.eyJzdWIiOiJmYWN0In0.c2lnbmF0dXJl"
        ];

        /// <summary>
        /// The diagnostics carry no key or token pattern, also none from the log lines, and of a job only the id and the state.
        /// </summary>
        [Fact]
        public void NodeProblemReport_DiagnosticsHoldNoSecret()
        {
            Guid jobId = Guid.NewGuid();
            NodeDiagnostics nodeDiagnostics = new()
            {
                CreatedAt = new DateTimeOffset(2026, 12, 22, 9, 14, 0, TimeSpan.Zero),
                ApplicationVersion = "0.1.0",
                NodeSessionState = NodeSessionState.Connected,
                NodeJobInfos = [new NodeJobInfo(jobId, "Secret job name", 1, 2, "secret message", "s…@…pl", true, true, false, false) { IsInterrupted = true }],
                LogLines =
                [
                    "token " + FakeSecrets[0] + " refused",
                    "job " + FakeSecrets[1],
                    "pat=" + FakeSecrets[2],
                    "Authorization: Bearer " + FakeSecrets[3],
                    "{\"token\":\"" + FakeSecrets[4] + "\"}",
                    "an ordinary line"
                ]
            };

            string text = DiGi.Node.UI.Query.DiagnosticsText(nodeDiagnostics)!;

            Assert.All(FakeSecrets, x => Assert.DoesNotContain(x, text));
            Assert.DoesNotContain("digi_", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("eyJ", text);
            Assert.Contains("Authorization: Bearer [removed]", text);
            Assert.Contains("an ordinary line", text);
            Assert.Contains("Log (last 6 lines):", text);
            Assert.Contains(jobId.ToString("D") + ": interrupted", text);
            Assert.DoesNotContain("Secret job name", text);
            Assert.DoesNotContain("secret message", text);
            Assert.DoesNotContain("s…@…pl", text);
            Assert.Contains("Log: could not be read", DiGi.Node.UI.Query.DiagnosticsText(new NodeDiagnostics()));
            Assert.Null(DiGi.Node.UI.Query.DiagnosticsText(null));
            Assert.Null(DiGi.Node.UI.Query.RedactedText(null));
        }

        /// <summary>
        /// The text shown is the text copied, a removed line is not copied, and the e-mail program gets only the address and the subject.
        /// </summary>
        [Fact]
        public void NodeProblemReport_CopiesTheShownTextAndOpensTheMail()
        {
            RunSta(() =>
            {
                List<string> copied = [];
                List<Uri> opened = [];
                string text = "DiGi Node diagnostics\r\nfirst line\r\nprivate machine name\r\nlast line\r\n";
                ProblemReportWindow problemReportWindow = new(text, "reports@example.com", "DiGi Node problem report & more", x => { copied.Add(x); return true; }, x => { opened.Add(x); return true; });
                TextBox textBox = Named<TextBox>(problemReportWindow, "TextBox_Text");
                Assert.Equal(text, textBox.Text);
                Assert.Equal("_Copy and open e-mail", Named<Button>(problemReportWindow, "Button_Send").Content);
                Assert.Empty(copied);
                Assert.Empty(opened);

                Click(problemReportWindow, "Button_Send");
                Assert.Equal(text, Assert.Single(copied));
                Assert.Equal("mailto:reports@example.com?subject=DiGi%20Node%20problem%20report%20%26%20more", Assert.Single(opened).AbsoluteUri);

                textBox.Text = text.Replace("private machine name\r\n", string.Empty);
                Assert.True(problemReportWindow.CopyAndOpen());
                Assert.Equal(textBox.Text, copied[1]);
                Assert.DoesNotContain("private machine name", copied[1]);

                textBox.Text = string.Empty;
                Assert.False(problemReportWindow.CopyAndOpen());
                Assert.Equal(2, copied.Count);
                Assert.Equal(2, opened.Count);

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// Without an address, and with a hostile one, the button only copies and no mail program opens.
        /// </summary>
        /// <param name="address">The address the server said.</param>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("reports@example.com?bcc=other@example.com")]
        [InlineData("a@b..c")]
        public void NodeProblemReport_NoMailProgramWithoutAUsableAddress(string? address)
        {
            RunSta(() =>
            {
                List<string> copied = [];
                ProblemReportWindow problemReportWindow = new("diagnostics", address, "subject", x => { copied.Add(x); return true; }, x => throw new InvalidOperationException("No mail program may open."));

                Assert.Equal("_Copy", Named<Button>(problemReportWindow, "Button_Send").Content);
                Assert.True(problemReportWindow.CopyAndOpen());
                Assert.Equal("diagnostics", Assert.Single(copied));
                Assert.StartsWith("Copied.", ShownText(problemReportWindow, "TextBlock_Result"));

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// When no e-mail program opens, the window says the address to write to; when the text cannot be copied, nothing opens.
        /// </summary>
        [Fact]
        public void NodeProblemReport_SaysTheAddressWhenNoMailProgramOpens()
        {
            RunSta(() =>
            {
                ProblemReportWindow problemReportWindow_NotCopied = new("diagnostics", "reports@example.com", "subject", x => false, x => throw new InvalidOperationException("Nothing was copied."));
                Assert.False(problemReportWindow_NotCopied.CopyAndOpen());
                Assert.StartsWith("The text could not be copied.", ShownText(problemReportWindow_NotCopied, "TextBlock_Result"));

                ProblemReportWindow problemReportWindow = new("diagnostics", "reports@example.com", "subject", x => true, x => false);
                Assert.False(problemReportWindow.CopyAndOpen());
                Assert.Contains("write to reports@example.com and paste", ShownText(problemReportWindow, "TextBlock_Result"));

                return Task.CompletedTask;
            });
        }

        /// <summary>
        /// A plain address gives a mail address; one that could end it, add a part or start another command, or that is no address at all, gives none.
        /// </summary>
        /// <param name="address">The address the server said.</param>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("example.com")]
        [InlineData("@example.com")]
        [InlineData("a@example")]
        [InlineData("a@b@example.com")]
        [InlineData("a @example.com")]
        [InlineData("a@example.com\r\nBcc: other@example.com")]
        [InlineData("a@example.com?body=x")]
        [InlineData("a@example.com&calc.exe")]
        [InlineData("a@example.com,other@example.com")]
        [InlineData("a@example.com;other@example.com")]
        [InlineData("mailto:a@example.com")]
        [InlineData("a%0d%0a@example.com")]
        [InlineData("a@example.com\"")]
        [InlineData("\\\\server\\a@example.com")]
        [InlineData("a@.pl")]
        [InlineData("a@..")]
        [InlineData("a@b..c")]
        [InlineData("a@b!.pl")]
        public void NodeProblemReport_HostileAddressIsRefused(string? address)
        {
            Assert.Null(DiGi.Node.UI.Query.MailUri(address, "subject"));
        }

        /// <summary>
        /// The last lines of the log, across the files of the logger and the swept ones, also from a file the logger holds open.
        /// </summary>
        [Fact]
        public void NodeProblemReport_LogLinesAreTheNewestOnes()
        {
            string directory = NewNodeDirectory();
            try
            {
                File.WriteAllText(Path.Combine(directory, "DiGi.Node.UI-2026-12-20.log"), "one\r\ntwo\r\n");
                File.WriteAllText(Path.Combine(directory, "log-20261222.txt"), "three\r\nfour\r\n");
                File.WriteAllText(Path.Combine(directory, "other.txt"), "not a log\r\n");

                using FileStream fileStream = new(Path.Combine(directory, "log-20261222_001.txt"), FileMode.Create, FileAccess.Write, FileShare.Read);
                fileStream.Write("five\r\n"u8);
                fileStream.Flush();

                Assert.Equal(["one", "two", "three", "four", "five"], DiGi.Node.UI.Query.LogLines(directory, 200));
                Assert.Equal(["four", "five"], DiGi.Node.UI.Query.LogLines(directory, 2));
                Assert.Empty(DiGi.Node.UI.Query.LogLines(Path.Combine(directory, "missing"), 200)!);

                // A file much longer than the part that is read from its end.
                File.WriteAllLines(Path.Combine(directory, "log-20261223.txt"), Enumerable.Range(0, 20000).Select(x => "line " + x));
                Assert.Equal(Enumerable.Range(19800, 200).Select(x => "line " + x), DiGi.Node.UI.Query.LogLines(directory, 200));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
