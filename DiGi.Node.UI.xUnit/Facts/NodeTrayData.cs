using DiGi.Node.UI.Classes;
using System;
using System.IO;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that what the tray remembers survives the serialization round trip and the copy constructor.
        /// </summary>
        [Fact]
        public void NodeTrayData_SerializationCheck()
        {
            NodeTrayData nodeTrayData = new(true, "problems@example.test");

            DiGi.Core.xUnit.Query.SerializationCheck(nodeTrayData);

            NodeTrayData copy = new(nodeTrayData);
            Assert.True(copy.IsBudgetNoticeClosed);
            Assert.Equal("problems@example.test", copy.ProblemReportAddress);
        }

        /// <summary>
        /// Verifies that the closed notice and the problem report address are still there after a restart, and that a written state replaces the earlier one.
        /// </summary>
        [Fact]
        public void NodeTrayData_WriteThenRead()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string path = Path.Combine(directoryPath, "state.json");

                NodeTrayData nodeTrayData = DiGi.Node.UI.Create.NodeTrayData(path);
                Assert.False(nodeTrayData.IsBudgetNoticeClosed);
                Assert.Null(nodeTrayData.ProblemReportAddress);

                Assert.True(DiGi.Node.UI.Modify.Write(new NodeTrayData(true, "problems@example.test"), path));
                nodeTrayData = DiGi.Node.UI.Create.NodeTrayData(path);
                Assert.True(nodeTrayData.IsBudgetNoticeClosed);
                Assert.Equal("problems@example.test", nodeTrayData.ProblemReportAddress);

                Assert.True(DiGi.Node.UI.Modify.Write(new NodeTrayData(true, null), path));
                nodeTrayData = DiGi.Node.UI.Create.NodeTrayData(path);
                Assert.True(nodeTrayData.IsBudgetNoticeClosed);
                Assert.Null(nodeTrayData.ProblemReportAddress);

                Assert.False(DiGi.Node.UI.Modify.Write((NodeTrayData?)null, path));
                Assert.True(DiGi.Node.UI.Create.NodeTrayData(path).IsBudgetNoticeClosed);
                Assert.False(DiGi.Node.UI.Modify.Write(nodeTrayData, null));
                Assert.False(DiGi.Node.UI.Create.NodeTrayData(null).IsBudgetNoticeClosed);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// Verifies that a damaged state file gives a state instead of an exception at the start of the tray, the empty state when it is no JSON object, and that it can be written again.
        /// </summary>
        [Theory]
        [InlineData("", true)]
        [InlineData("\0\0\0\0", true)]
        [InlineData("{\"IsBudgetNoticeClosed\":tr", true)]
        [InlineData("[true]", true)]
        [InlineData("null", true)]
        [InlineData("{}", true)]
        [InlineData("{\"IsBudgetNoticeClosed\":\"yes\"}", false)]
        [InlineData("{\"IsBudgetNoticeClosed\":1,\"ProblemReportAddress\":{}}", false)]
        [InlineData("{\"ProblemReportAddress\":5}", false)]
        public void NodeTrayData_DamagedFile(string text, bool isEmpty)
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string path = Path.Combine(directoryPath, "state.json");
                File.WriteAllText(path, text);

                NodeTrayData nodeTrayData = DiGi.Node.UI.Create.NodeTrayData(path);

                Assert.NotNull(nodeTrayData);
                if (isEmpty)
                {
                    Assert.False(nodeTrayData.IsBudgetNoticeClosed);
                    Assert.Null(nodeTrayData.ProblemReportAddress);
                }

                Assert.True(DiGi.Node.UI.Modify.Write(new NodeTrayData(true, null), path));
                Assert.True(DiGi.Node.UI.Create.NodeTrayData(path).IsBudgetNoticeClosed);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// Verifies that a file that names a property twice does not throw out of the readers of the data folder, which run unguarded at the start of the tray.
        /// </summary>
        [Theory]
        [InlineData("state.json", "IsBudgetNoticeClosed")]
        [InlineData("identity.json", "KeyName")]
        [InlineData("settings.json", "Paused")]
        public void NodeTrayData_DuplicatedPropertyDoesNotThrow(string fileName, string propertyName)
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string path = Path.Combine(directoryPath, fileName);
                File.WriteAllText(path, $"{{\"{propertyName}\":true,\"{propertyName}\":false}}");

                Exception? exception = Record.Exception(() =>
                {
                    switch (fileName)
                    {
                        case "state.json":
                            DiGi.Node.UI.Create.NodeTrayData(path);
                            break;

                        case "identity.json":
                            DiGi.Node.UI.Create.NodeIdentity(path);
                            break;

                        default:
                            DiGi.Node.UI.Create.NodeSettingOptions(path);
                            break;
                    }
                });

                Assert.Null(exception);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }
}
