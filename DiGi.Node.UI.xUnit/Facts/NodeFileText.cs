using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A path that names no file gives null at once: null, white space, a missing file and a directory.
        /// </summary>
        [Fact]
        public void NodeFileText_NoFileGivesNull()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                Assert.Null(DiGi.Node.UI.Query.FileText(null));
                Assert.Null(DiGi.Node.UI.Query.FileText(" "));
                Assert.Null(DiGi.Node.UI.Query.FileText(Path.Combine(directoryPath, "missing.json")));
                Assert.Null(DiGi.Node.UI.Query.FileText(directoryPath));
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// A file that stays held is given up after the attempts, 100 ms apart.
        /// </summary>
        [MediumFact]
        public void NodeFileText_HeldFileIsGivenUp()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string path = Path.Combine(directoryPath, "held.json");
                File.WriteAllText(path, "content");
                Assert.Equal("content", DiGi.Node.UI.Query.FileText(path));

                using FileStream fileStream = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Stopwatch stopwatch = Stopwatch.StartNew();

                Assert.Null(DiGi.Node.UI.Query.FileText(path, 3));
                Assert.True(stopwatch.ElapsedMilliseconds >= 180);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        /// <summary>
        /// A file held by another program for a moment is waited for: its text, the identity and the settings are read, so a held file does not count as a damaged one.
        /// </summary>
        [MediumFact]
        public void NodeFileText_FileHeldForAMomentIsWaitedFor()
        {
            string directoryPath = NewNodeDirectory();
            try
            {
                string path_Identity = Path.Combine(directoryPath, "identity.json");
                string path_Settings = Path.Combine(directoryPath, "settings.json");
                Guid nodeId = Guid.NewGuid();
                Assert.True(new NodeIdentity(nodeId, "node.key", NodeKeyKind.Software, null, DateTimeOffset.UtcNow).Write(path_Identity));
                Assert.True(new NodeSettingOptions() { MaxCpuPercent = 40 }.Write(path_Settings));

                Assert.Equal(File.ReadAllText(path_Identity), WhileHeld(path_Identity, () => DiGi.Node.UI.Query.FileText(path_Identity)));
                Assert.Equal(nodeId, WhileHeld(path_Identity, () => DiGi.Node.UI.Create.NodeIdentity(path_Identity))?.NodeId);
                Assert.Equal(40, WhileHeld(path_Settings, () => DiGi.Node.UI.Create.NodeSettingOptions(path_Settings)).MaxCpuPercent);
            }
            finally
            {
                Directory.Delete(directoryPath, true);
            }
        }

        // Runs a read while the file is held, and lets it go after 400 ms; the read has to outlast the hold.
        private static T WhileHeld<T>(string path, Func<T> func)
        {
            FileStream fileStream = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Stopwatch stopwatch = Stopwatch.StartNew();
            Task task = Task.Delay(400).ContinueWith(x => fileStream.Dispose(), TaskScheduler.Default);

            T result = func();

            Assert.True(stopwatch.ElapsedMilliseconds >= 300);
            task.Wait();

            return result;
        }
    }
}
