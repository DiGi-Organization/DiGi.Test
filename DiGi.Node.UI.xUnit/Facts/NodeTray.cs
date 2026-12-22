using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Enums;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that a pause wins over pairing and that an unpaused machine shows NotPaired or Disconnected.
        /// </summary>
        /// <param name="paired">Whether the machine is connected to a DiGi account.</param>
        /// <param name="paused">Whether the user paused the machine.</param>
        /// <param name="expected">The expected tray state.</param>
        [Theory]
        [InlineData(false, false, NodeTrayState.NotPaired)]
        [InlineData(true, false, NodeTrayState.Disconnected)]
        [InlineData(false, true, NodeTrayState.Paused)]
        [InlineData(true, true, NodeTrayState.Paused)]
        public void NodeTray_TrayState(bool paired, bool paused, NodeTrayState expected)
        {
            Assert.Equal(expected, DiGi.Node.UI.Query.TrayState(paired, paused));
        }

        /// <summary>
        /// Verifies that every tray state draws exactly the colour the source says, and that NotPaired draws none.
        /// </summary>
        /// <param name="nodeTrayState">The state of this machine as the tray icon shows it.</param>
        /// <param name="red">The expected red component, or null when no dot is drawn.</param>
        /// <param name="green">The expected green component.</param>
        /// <param name="blue">The expected blue component.</param>
        [Theory]
        [InlineData(NodeTrayState.NotPaired, null, null, null)]
        [InlineData(NodeTrayState.Available, 22, 163, 74)]
        [InlineData(NodeTrayState.Busy, 37, 99, 235)]
        [InlineData(NodeTrayState.Paused, 107, 114, 128)]
        [InlineData(NodeTrayState.Disconnected, 220, 38, 38)]
        [InlineData(NodeTrayState.UpdateAvailable, 217, 119, 6)]
        public void NodeTray_IndicatorColor(NodeTrayState nodeTrayState, int? red, int? green, int? blue)
        {
            System.Drawing.Color? expected = red is not null ? System.Drawing.Color.FromArgb(red.Value, green!.Value, blue!.Value) : null;

            Assert.Equal(expected, DiGi.Node.UI.Query.IndicatorColor(nodeTrayState));
        }

        /// <summary>
        /// Verifies that every tray state has a non-empty text and that no two states share one.
        /// </summary>
        [Fact]
        public void NodeTray_StateText()
        {
            List<string> stateTexts = [];

            foreach (NodeTrayState nodeTrayState in Enum.GetValues<NodeTrayState>())
            {
                string stateText = DiGi.Node.UI.Query.StateText(nodeTrayState);

                Assert.False(string.IsNullOrEmpty(stateText));
                Assert.DoesNotContain(stateText, stateTexts);

                stateTexts.Add(stateText);
            }
        }

        /// <summary>
        /// Verifies that the hover text joins the name and the state with an em dash.
        /// </summary>
        /// <param name="name">The name shown before the state.</param>
        /// <param name="nodeTrayState">The state of this machine as the tray icon shows it.</param>
        [Theory]
        [InlineData("workstation", NodeTrayState.Available)]
        [InlineData("workstation", NodeTrayState.Busy)]
        [InlineData("workstation", NodeTrayState.Paused)]
        public void NodeTray_HoverText_JoinsNameAndState(string name, NodeTrayState nodeTrayState)
        {
            Assert.Equal(name + " \u2014 " + DiGi.Node.UI.Query.StateText(nodeTrayState), DiGi.Node.UI.Query.HoverText(name, nodeTrayState));
        }

        /// <summary>
        /// Verifies that a null or blank name gives the state text alone.
        /// </summary>
        /// <param name="name">The null, empty or blank name.</param>
        /// <param name="nodeTrayState">The state of this machine as the tray icon shows it.</param>
        [Theory]
        [InlineData(null, NodeTrayState.Available)]
        [InlineData("", NodeTrayState.Busy)]
        [InlineData("   ", NodeTrayState.Paused)]
        public void NodeTray_HoverText_BlankNameGivesStateText(string? name, NodeTrayState nodeTrayState)
        {
            Assert.Equal(DiGi.Node.UI.Query.StateText(nodeTrayState), DiGi.Node.UI.Query.HoverText(name, nodeTrayState));
        }

        /// <summary>
        /// Verifies that a 300-character name is shortened to at most 127 characters, ends with the state and carries a single ellipsis.
        /// </summary>
        /// <param name="nodeTrayState">The state of this machine as the tray icon shows it.</param>
        [Theory]
        [InlineData(NodeTrayState.Available)]
        [InlineData(NodeTrayState.Busy)]
        [InlineData(NodeTrayState.Paused)]
        public void NodeTray_HoverText_LongNameIsShortened(NodeTrayState nodeTrayState)
        {
            string name = new('a', 300);

            string hoverText = DiGi.Node.UI.Query.HoverText(name, nodeTrayState);
            string suffix = " \u2014 " + DiGi.Node.UI.Query.StateText(nodeTrayState);

            Assert.True(hoverText.Length <= 127);
            Assert.EndsWith(suffix, hoverText);
            Assert.Contains("\u2026", hoverText);
            Assert.Equal(1, hoverText.Count(c => c == '\u2026'));
        }

        /// <summary>
        /// Verifies that a name made of surrogate pairs never leaves a lone surrogate before the ellipsis.
        /// </summary>
        [Fact]
        public void NodeTray_HoverText_SurrogatePairsStayIntact()
        {
            string name = string.Concat(Enumerable.Repeat("\ud83d\ude00", 100));

            string hoverText = DiGi.Node.UI.Query.HoverText(name, NodeTrayState.Available);
            int ellipsisIndex = hoverText.IndexOf('\u2026');

            Assert.True(ellipsisIndex >= 0);
            Assert.True(char.IsLowSurrogate(hoverText[ellipsisIndex - 1]));
            Assert.Equal(0, ellipsisIndex % 2);
        }

        /// <summary>
        /// Verifies that the machine name falls back to the Windows computer name and honours a set display name.
        /// </summary>
        [Fact]
        public void NodeTray_MachineName()
        {
            Assert.Equal(Environment.MachineName, DiGi.Node.UI.Query.MachineName(null));
            Assert.Equal(Environment.MachineName, DiGi.Node.UI.Query.MachineName(new()));

            NodeSettingOptions nodeSettingOptions = new() { DisplayName = "my-machine" };

            Assert.Equal("my-machine", DiGi.Node.UI.Query.MachineName(nodeSettingOptions));
        }

        /// <summary>
        /// Verifies that unusable texts return to the Windows computer name and that surrounding blanks are trimmed.
        /// </summary>
        /// <param name="text">The text the user entered.</param>
        /// <param name="expected">The expected display name, or null when the Windows name is to be used.</param>
        [Theory]
        [InlineData(null, null)]
        [InlineData("", null)]
        [InlineData("   ", null)]
        [InlineData("  my-machine  ", "my-machine")]
        [InlineData("\tmy-machine\r\n", "my-machine")]
        public void NodeTray_DisplayName(string? text, string? expected)
        {
            Assert.Equal(expected, DiGi.Node.UI.Query.DisplayName(text));
        }

        /// <summary>
        /// Verifies that the machine's own name returns to the Windows computer name.
        /// </summary>
        [Fact]
        public void NodeTray_DisplayName_MachineNameReturnsNull()
        {
            Assert.Null(DiGi.Node.UI.Query.DisplayName(Environment.MachineName));
        }

        /// <summary>
        /// Verifies that the autostart argument is found in any letter case and that null, empty or other arguments find none.
        /// </summary>
        /// <param name="arguments">The command line arguments of this start.</param>
        /// <param name="expected">The expected answer whether the application autostarts.</param>
        [Theory]
        [InlineData(new[] { "--autostart" }, true)]
        [InlineData(new[] { "--AUTOSTART" }, true)]
        [InlineData(new[] { "--Autostart" }, true)]
        [InlineData(new[] { "--autostart", "--other" }, true)]
        [InlineData(null, false)]
        [InlineData(new string[] { }, false)]
        [InlineData(new[] { "--other" }, false)]
        public void NodeTray_IsAutostart(string[]? arguments, bool expected)
        {
            Assert.Equal(expected, DiGi.Node.UI.Query.IsAutostart(arguments));
        }

        /// <summary>
        /// Verifies that a path with spaces is quoted and followed by the autostart argument.
        /// </summary>
        /// <param name="path">The full path of the executable.</param>
        /// <param name="expected">The expected command, or null when the path is null or blank.</param>
        [Theory]
        [InlineData(null, null)]
        [InlineData("", null)]
        [InlineData("   ", null)]
        [InlineData("C:\\Program Files\\DiGi\\node.exe", "\"C:\\Program Files\\DiGi\\node.exe\" --autostart")]
        public void NodeTray_RunCommand(string? path, string? expected)
        {
            Assert.Equal(expected, DiGi.Node.UI.Query.RunCommand(path));
        }
    }
}