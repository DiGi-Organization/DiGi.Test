using DiGi.Node.UI.Enums;
using System;
using System.Globalization;
using System.Linq;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies which verification addresses the browser is sent to and how the user code is put into them.
        /// </summary>
        /// <param name="verificationUri">The address the server answered.</param>
        /// <param name="expected">The address to open, or null when it is refused.</param>
        [Theory]
        [InlineData("https://gis.digiproject.uk", "https://gis.digiproject.uk/settings/nodes/pair?code=ABCD-2345")]
        [InlineData("https://gis.digiproject.uk/", "https://gis.digiproject.uk/settings/nodes/pair?code=ABCD-2345")]
        [InlineData("https://GIS.DigiProject.uk:443", "https://gis.digiproject.uk/settings/nodes/pair?code=ABCD-2345")]
        [InlineData("https://gis.digiproject.uk/approve", "https://gis.digiproject.uk/approve?code=ABCD-2345")]
        [InlineData("https://gis.digiproject.uk/approve?lang=en", "https://gis.digiproject.uk/approve?lang=en&code=ABCD-2345")]
        [InlineData("http://gis.digiproject.uk", null)]
        [InlineData("file://gis.digiproject.uk/c$/a.exe", null)]
        [InlineData("https://user@gis.digiproject.uk", null)]
        [InlineData("https://gis.digiproject.uk@example.test", null)]
        [InlineData("https://example.test", null)]
        [InlineData("https://digiproject.uk", null)]
        [InlineData("https://gis.digiproject.uk.example.test", null)]
        [InlineData("https://gis.digiproject.uk:8443", null)]
        [InlineData("/settings/nodes/pair", null)]
        [InlineData("calc.exe", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void NodeConnectionQuery_PairingUri(string? verificationUri, string? expected)
        {
            Assert.Equal(expected, DiGi.Node.UI.Query.PairingUri(verificationUri, "ABCD-2345")?.AbsoluteUri);
        }

        /// <summary>
        /// Verifies that the user code is escaped and that no address is built without one.
        /// </summary>
        [Fact]
        public void NodeConnectionQuery_PairingUri_UserCode()
        {
            Assert.Equal("?code=a%26x%3D1%20b%23", DiGi.Node.UI.Query.PairingUri(DiGi.Node.Constants.Default.PairingVerificationUri, "a&x=1 b#")?.Query);
            Assert.Null(DiGi.Node.UI.Query.PairingUri(DiGi.Node.Constants.Default.PairingVerificationUri, null));
            Assert.Null(DiGi.Node.UI.Query.PairingUri(DiGi.Node.Constants.Default.PairingVerificationUri, " "));
        }

        /// <summary>
        /// Verifies that the next key name raises the number of the current one, also under pl-PL.
        /// </summary>
        [Fact]
        public void NodeConnectionQuery_NextNodeKeyName()
        {
            Guid guid = Guid.Parse("33333333-3333-3333-3333-333333333333");
            string prefix = "DiGi.Node-" + guid.ToString("D") + "-";

            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                foreach (string name in new[] { "", "pl-PL" })
                {
                    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);

                    Assert.Equal(prefix + "2", DiGi.Node.UI.Query.NextNodeKeyName(null, guid));
                    Assert.Equal(prefix + "2", DiGi.Node.UI.Query.NextNodeKeyName("DiGi.Node-55555555-5555-5555-5555-55555555555a-1", guid));
                    Assert.Equal(prefix + "10", DiGi.Node.UI.Query.NextNodeKeyName(prefix + "9", guid));
                    Assert.Equal(prefix + "1001", DiGi.Node.UI.Query.NextNodeKeyName(prefix + "1000", guid));
                    Assert.Equal(prefix + "2", DiGi.Node.UI.Query.NextNodeKeyName("name", guid));
                    Assert.Equal(prefix + "2", DiGi.Node.UI.Query.NextNodeKeyName("name-abc", guid));
                    Assert.Equal(prefix + "2", DiGi.Node.UI.Query.NextNodeKeyName("name-" + int.MaxValue.ToString(CultureInfo.InvariantCulture), guid));
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }
        }

        /// <summary>
        /// Verifies that the pause doubles with every failure and never exceeds the longest.
        /// </summary>
        /// <param name="failures">The failures in a row.</param>
        /// <param name="seconds">The expected pause.</param>
        [Theory]
        [InlineData(int.MinValue, 5)]
        [InlineData(0, 5)]
        [InlineData(1, 5)]
        [InlineData(2, 10)]
        [InlineData(4, 40)]
        [InlineData(6, 160)]
        [InlineData(7, 300)]
        [InlineData(int.MaxValue, 300)]
        public void NodeConnectionQuery_RetryDelay(int failures, int seconds)
        {
            Assert.Equal(TimeSpan.FromSeconds(seconds), DiGi.Node.UI.Query.RetryDelay(failures, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)));
        }

        /// <summary>
        /// Verifies the tray state of every state of the connection; a pause comes first.
        /// </summary>
        /// <param name="nodeSessionState">The state of the connection.</param>
        /// <param name="expected">The tray state of a machine that is not paused.</param>
        [Theory]
        [InlineData(NodeSessionState.NotPaired, NodeTrayState.NotPaired)]
        [InlineData(NodeSessionState.Connected, NodeTrayState.Available)]
        [InlineData(NodeSessionState.Offline, NodeTrayState.Disconnected)]
        [InlineData(NodeSessionState.Refused, NodeTrayState.Disconnected)]
        [InlineData(NodeSessionState.UpdateRequired, NodeTrayState.UpdateAvailable)]
        public void NodeConnectionQuery_TrayState(NodeSessionState nodeSessionState, NodeTrayState expected)
        {
            Assert.Equal(expected, DiGi.Node.UI.Query.TrayState(nodeSessionState, false));
            Assert.Equal(NodeTrayState.Paused, DiGi.Node.UI.Query.TrayState(nodeSessionState, true));
        }

        /// <summary>
        /// Verifies the text of every state of the connection and the hover text built from it.
        /// </summary>
        [Fact]
        public void NodeConnectionQuery_StateText()
        {
            Assert.Equal(["Not paired", "Connected", "Offline", "Update required", "Removed"], Enum.GetValues<NodeSessionState>().Select(x => DiGi.Node.UI.Query.StateText(x)));
            Assert.Equal("node \u2014 Removed", DiGi.Node.UI.Query.HoverText("node", "Removed"));
            Assert.Equal("Removed", DiGi.Node.UI.Query.HoverText(" ", "Removed"));
            Assert.Equal(127, DiGi.Node.UI.Query.HoverText(new string('a', 200), "Update required").Length);
        }
    }
}
