using DiGi.Node.UI.Classes;
using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the default settings carry no error and that every int property equals the DefaultValue of the definition with the same Key.
        /// </summary>
        [Fact]
        public void NodeSettingFile_DefaultsHaveNoErrorsAndMatchDefinitions()
        {
            NodeSettingOptions nodeSettingOptions = new();

            Assert.Empty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);

            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.MaxCpuPercent)).DefaultValue, nodeSettingOptions.MaxCpuPercent);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.MaxMemoryPercent)).DefaultValue, nodeSettingOptions.MaxMemoryPercent);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.MinFreeMemoryGiB)).DefaultValue, nodeSettingOptions.MinFreeMemoryGiB);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.MaxDataDiskGiB)).DefaultValue, nodeSettingOptions.MaxDataDiskGiB);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.MinFreeDiskGiB)).DefaultValue, nodeSettingOptions.MinFreeDiskGiB);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.PackageCacheGiB)).DefaultValue, nodeSettingOptions.PackageCacheGiB);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.ArtifactCacheGiB)).DefaultValue, nodeSettingOptions.ArtifactCacheGiB);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.MaxConcurrentJobs)).DefaultValue, nodeSettingOptions.MaxConcurrentJobs);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.IdleMinutes)).DefaultValue, nodeSettingOptions.IdleMinutes);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.InUseCpuPercent)).DefaultValue, nodeSettingOptions.InUseCpuPercent);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.StopOnBatteryPercent)).DefaultValue, nodeSettingOptions.StopOnBatteryPercent);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == nameof(NodeSettingOptions.LogDays)).DefaultValue, nodeSettingOptions.LogDays);
        }

        /// <summary>
        /// Verifies that the null settings give a null error list.
        /// </summary>
        [Fact]
        public void NodeSettingFile_NullGivesNullErrorList()
        {
            Assert.Null(DiGi.Node.UI.Query.NodeSettingErrors(null));
        }

        /// <summary>
        /// Verifies that every int property one below its Minimum and one above its Maximum gives at least one error naming it.
        /// </summary>
        /// <param name="name">The name of the int property to check.</param>
        [Theory]
        [InlineData(nameof(NodeSettingOptions.MaxCpuPercent))]
        [InlineData(nameof(NodeSettingOptions.MaxMemoryPercent))]
        [InlineData(nameof(NodeSettingOptions.MinFreeMemoryGiB))]
        [InlineData(nameof(NodeSettingOptions.MaxDataDiskGiB))]
        [InlineData(nameof(NodeSettingOptions.MinFreeDiskGiB))]
        [InlineData(nameof(NodeSettingOptions.PackageCacheGiB))]
        [InlineData(nameof(NodeSettingOptions.ArtifactCacheGiB))]
        [InlineData(nameof(NodeSettingOptions.MaxConcurrentJobs))]
        [InlineData(nameof(NodeSettingOptions.IdleMinutes))]
        [InlineData(nameof(NodeSettingOptions.InUseCpuPercent))]
        [InlineData(nameof(NodeSettingOptions.StopOnBatteryPercent))]
        [InlineData(nameof(NodeSettingOptions.LogDays))]
        public void NodeSettingFile_IntPropertyOutsideRangeIsRefused(string name)
        {
            DiGi.Node.Classes.NodeSettingDefinition nodeSettingDefinition = DiGi.Node.Create.NodeSettingDefinitions().First(x => x.Key == name);
            PropertyInfo propertyInfo = typeof(NodeSettingOptions).GetProperty(name)!;

            int minimum = (int)nodeSettingDefinition.Minimum;
            int maximum = (int)nodeSettingDefinition.Maximum;

            NodeSettingOptions nodeSettingOptions = new();
            propertyInfo.SetValue(nodeSettingOptions, minimum - 1);
            Assert.Contains(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!, x => x.Contains(name));

            nodeSettingOptions = new();
            propertyInfo.SetValue(nodeSettingOptions, maximum + 1);
            Assert.Contains(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!, x => x.Contains(name));
        }

        /// <summary>
        /// Verifies that PackageCacheGiB + ArtifactCacheGiB above MaxDataDiskGiB is refused while the equal sum is allowed, and that InUseCpuPercent above MaxCpuPercent is refused while the equal value is allowed.
        /// </summary>
        [Fact]
        public void NodeSettingFile_CacheSumAndInUseCpuAreCheckedAgainstTheirLimits()
        {
            NodeSettingOptions nodeSettingOptions = new();
            nodeSettingOptions.PackageCacheGiB = 25;
            nodeSettingOptions.ArtifactCacheGiB = 25;
            nodeSettingOptions.MaxDataDiskGiB = 50;
            Assert.Empty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);

            nodeSettingOptions = new();
            nodeSettingOptions.PackageCacheGiB = 25;
            nodeSettingOptions.ArtifactCacheGiB = 25;
            nodeSettingOptions.MaxDataDiskGiB = 49;
            Assert.NotEmpty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);

            nodeSettingOptions = new();
            nodeSettingOptions.MaxCpuPercent = 10;
            nodeSettingOptions.InUseCpuPercent = 50;
            Assert.NotEmpty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);

            nodeSettingOptions = new();
            nodeSettingOptions.MaxCpuPercent = 50;
            nodeSettingOptions.InUseCpuPercent = 50;
            Assert.Empty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);
        }

        /// <summary>
        /// Verifies that a null or 100 character DisplayName is allowed while an empty, 101 character or control character one is refused.
        /// </summary>
        [Fact]
        public void NodeSettingFile_DisplayNameRules()
        {
            NodeSettingOptions nodeSettingOptions = new();
            nodeSettingOptions.DisplayName = null;
            Assert.Empty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);

            nodeSettingOptions = new();
            nodeSettingOptions.DisplayName = new string('a', 100);
            Assert.Empty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);

            nodeSettingOptions = new();
            nodeSettingOptions.DisplayName = string.Empty;
            Assert.NotEmpty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);

            nodeSettingOptions = new();
            nodeSettingOptions.DisplayName = new string('a', 101);
            Assert.NotEmpty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);

            nodeSettingOptions = new();
            nodeSettingOptions.DisplayName = "node\u0001";
            Assert.NotEmpty(DiGi.Node.UI.Query.NodeSettingErrors(nodeSettingOptions)!);
        }

        /// <summary>
        /// Verifies that a settings instance with every property set to a non-default value survives the serialization check and is copied member by member.
        /// </summary>
        [Fact]
        public void NodeSettingFile_SerializationRoundTrip()
        {
            NodeSettingOptions nodeSettingOptions = new();
            nodeSettingOptions.DisplayName = "Node";
            nodeSettingOptions.StartWithWindows = false;
            nodeSettingOptions.MaxCpuPercent = 80;
            nodeSettingOptions.MaxMemoryPercent = 70;
            nodeSettingOptions.MinFreeMemoryGiB = 8;
            nodeSettingOptions.MaxDataDiskGiB = 100;
            nodeSettingOptions.MinFreeDiskGiB = 30;
            nodeSettingOptions.PackageCacheGiB = 10;
            nodeSettingOptions.ArtifactCacheGiB = 20;
            nodeSettingOptions.MaxConcurrentJobs = 4;
            nodeSettingOptions.OnlyWhenIdle = true;
            nodeSettingOptions.IdleMinutes = 10;
            nodeSettingOptions.InUseCpuPercent = 20;
            nodeSettingOptions.Paused = true;
            nodeSettingOptions.AutoApproveOwnScripts = true;
            nodeSettingOptions.AcceptSharedJobs = true;
            nodeSettingOptions.OwnerJobsFirst = false;
            nodeSettingOptions.RunOnBattery = true;
            nodeSettingOptions.StopOnBatteryPercent = 40;
            nodeSettingOptions.KeepAwakeWhileRunning = false;
            nodeSettingOptions.UpdateWhenIdle = true;
            nodeSettingOptions.QuietWhileWorking = true;
            nodeSettingOptions.LogDays = 30;

            DiGi.Core.xUnit.Query.SerializationCheck(nodeSettingOptions);

            NodeSettingOptions nodeSettingOptionsCopy = new(nodeSettingOptions);

            Assert.Equal(nodeSettingOptions.DisplayName, nodeSettingOptionsCopy.DisplayName);
            Assert.Equal(nodeSettingOptions.StartWithWindows, nodeSettingOptionsCopy.StartWithWindows);
            Assert.Equal(nodeSettingOptions.MaxCpuPercent, nodeSettingOptionsCopy.MaxCpuPercent);
            Assert.Equal(nodeSettingOptions.MaxMemoryPercent, nodeSettingOptionsCopy.MaxMemoryPercent);
            Assert.Equal(nodeSettingOptions.MinFreeMemoryGiB, nodeSettingOptionsCopy.MinFreeMemoryGiB);
            Assert.Equal(nodeSettingOptions.MaxDataDiskGiB, nodeSettingOptionsCopy.MaxDataDiskGiB);
            Assert.Equal(nodeSettingOptions.MinFreeDiskGiB, nodeSettingOptionsCopy.MinFreeDiskGiB);
            Assert.Equal(nodeSettingOptions.PackageCacheGiB, nodeSettingOptionsCopy.PackageCacheGiB);
            Assert.Equal(nodeSettingOptions.ArtifactCacheGiB, nodeSettingOptionsCopy.ArtifactCacheGiB);
            Assert.Equal(nodeSettingOptions.MaxConcurrentJobs, nodeSettingOptionsCopy.MaxConcurrentJobs);
            Assert.Equal(nodeSettingOptions.OnlyWhenIdle, nodeSettingOptionsCopy.OnlyWhenIdle);
            Assert.Equal(nodeSettingOptions.IdleMinutes, nodeSettingOptionsCopy.IdleMinutes);
            Assert.Equal(nodeSettingOptions.InUseCpuPercent, nodeSettingOptionsCopy.InUseCpuPercent);
            Assert.Equal(nodeSettingOptions.Paused, nodeSettingOptionsCopy.Paused);
            Assert.Equal(nodeSettingOptions.AutoApproveOwnScripts, nodeSettingOptionsCopy.AutoApproveOwnScripts);
            Assert.Equal(nodeSettingOptions.AcceptSharedJobs, nodeSettingOptionsCopy.AcceptSharedJobs);
            Assert.Equal(nodeSettingOptions.OwnerJobsFirst, nodeSettingOptionsCopy.OwnerJobsFirst);
            Assert.Equal(nodeSettingOptions.RunOnBattery, nodeSettingOptionsCopy.RunOnBattery);
            Assert.Equal(nodeSettingOptions.StopOnBatteryPercent, nodeSettingOptionsCopy.StopOnBatteryPercent);
            Assert.Equal(nodeSettingOptions.KeepAwakeWhileRunning, nodeSettingOptionsCopy.KeepAwakeWhileRunning);
            Assert.Equal(nodeSettingOptions.UpdateWhenIdle, nodeSettingOptionsCopy.UpdateWhenIdle);
            Assert.Equal(nodeSettingOptions.QuietWhileWorking, nodeSettingOptionsCopy.QuietWhileWorking);
            Assert.Equal(nodeSettingOptions.LogDays, nodeSettingOptionsCopy.LogDays);
        }

        /// <summary>
        /// Verifies that writing and reading the settings file gives the same values and leaves no ".tmp" file behind.
        /// </summary>
        [Fact]
        public void NodeSettingFile_WriteThenReadKeepsValuesAndLeavesNoTmpFile()
        {
            string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "settings.json");

                NodeSettingOptions nodeSettingOptions = new();
                nodeSettingOptions.DisplayName = "Node";
                nodeSettingOptions.StartWithWindows = false;
                nodeSettingOptions.MaxCpuPercent = 80;
                nodeSettingOptions.MaxMemoryPercent = 70;
                nodeSettingOptions.MinFreeMemoryGiB = 8;
                nodeSettingOptions.MaxDataDiskGiB = 100;
                nodeSettingOptions.MinFreeDiskGiB = 30;
                nodeSettingOptions.PackageCacheGiB = 10;
                nodeSettingOptions.ArtifactCacheGiB = 20;
                nodeSettingOptions.MaxConcurrentJobs = 4;
                nodeSettingOptions.OnlyWhenIdle = true;
                nodeSettingOptions.IdleMinutes = 10;
                nodeSettingOptions.InUseCpuPercent = 20;
                nodeSettingOptions.Paused = true;
                nodeSettingOptions.AutoApproveOwnScripts = true;
                nodeSettingOptions.AcceptSharedJobs = true;
                nodeSettingOptions.OwnerJobsFirst = false;
                nodeSettingOptions.RunOnBattery = true;
                nodeSettingOptions.StopOnBatteryPercent = 40;
                nodeSettingOptions.KeepAwakeWhileRunning = false;
                nodeSettingOptions.UpdateWhenIdle = true;
                nodeSettingOptions.QuietWhileWorking = true;
                nodeSettingOptions.LogDays = 30;

                Assert.True(nodeSettingOptions.Write(path));

                NodeSettingOptions nodeSettingOptionsRead = DiGi.Node.UI.Create.NodeSettingOptions(path);

                Assert.Equal(nodeSettingOptions.DisplayName, nodeSettingOptionsRead.DisplayName);
                Assert.Equal(nodeSettingOptions.StartWithWindows, nodeSettingOptionsRead.StartWithWindows);
                Assert.Equal(nodeSettingOptions.MaxCpuPercent, nodeSettingOptionsRead.MaxCpuPercent);
                Assert.Equal(nodeSettingOptions.MaxMemoryPercent, nodeSettingOptionsRead.MaxMemoryPercent);
                Assert.Equal(nodeSettingOptions.MinFreeMemoryGiB, nodeSettingOptionsRead.MinFreeMemoryGiB);
                Assert.Equal(nodeSettingOptions.MaxDataDiskGiB, nodeSettingOptionsRead.MaxDataDiskGiB);
                Assert.Equal(nodeSettingOptions.MinFreeDiskGiB, nodeSettingOptionsRead.MinFreeDiskGiB);
                Assert.Equal(nodeSettingOptions.PackageCacheGiB, nodeSettingOptionsRead.PackageCacheGiB);
                Assert.Equal(nodeSettingOptions.ArtifactCacheGiB, nodeSettingOptionsRead.ArtifactCacheGiB);
                Assert.Equal(nodeSettingOptions.MaxConcurrentJobs, nodeSettingOptionsRead.MaxConcurrentJobs);
                Assert.Equal(nodeSettingOptions.OnlyWhenIdle, nodeSettingOptionsRead.OnlyWhenIdle);
                Assert.Equal(nodeSettingOptions.IdleMinutes, nodeSettingOptionsRead.IdleMinutes);
                Assert.Equal(nodeSettingOptions.InUseCpuPercent, nodeSettingOptionsRead.InUseCpuPercent);
                Assert.Equal(nodeSettingOptions.Paused, nodeSettingOptionsRead.Paused);
                Assert.Equal(nodeSettingOptions.AutoApproveOwnScripts, nodeSettingOptionsRead.AutoApproveOwnScripts);
                Assert.Equal(nodeSettingOptions.AcceptSharedJobs, nodeSettingOptionsRead.AcceptSharedJobs);
                Assert.Equal(nodeSettingOptions.OwnerJobsFirst, nodeSettingOptionsRead.OwnerJobsFirst);
                Assert.Equal(nodeSettingOptions.RunOnBattery, nodeSettingOptionsRead.RunOnBattery);
                Assert.Equal(nodeSettingOptions.StopOnBatteryPercent, nodeSettingOptionsRead.StopOnBatteryPercent);
                Assert.Equal(nodeSettingOptions.KeepAwakeWhileRunning, nodeSettingOptionsRead.KeepAwakeWhileRunning);
                Assert.Equal(nodeSettingOptions.UpdateWhenIdle, nodeSettingOptionsRead.UpdateWhenIdle);
                Assert.Equal(nodeSettingOptions.QuietWhileWorking, nodeSettingOptionsRead.QuietWhileWorking);
                Assert.Equal(nodeSettingOptions.LogDays, nodeSettingOptionsRead.LogDays);

                Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Verifies that a missing file, a damaged file, a JSON array and a file with MaxCpuPercent 99 each give the defaults.
        /// </summary>
        [Fact]
        public void NodeSettingFile_MissingDamagedArrayAndOutOfRangeFileGiveDefaults()
        {
            string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                NodeSettingOptions nodeSettingOptionsDefaults = new();

                NodeSettingOptions nodeSettingOptionsMissing = DiGi.Node.UI.Create.NodeSettingOptions(Path.Combine(directory, "missing.json"));
                AssertNodeSettingFileDefaults(nodeSettingOptionsMissing, nodeSettingOptionsDefaults);

                string damagedPath = Path.Combine(directory, "damaged.json");
                File.WriteAllText(damagedPath, "{ not json");
                AssertNodeSettingFileDefaults(DiGi.Node.UI.Create.NodeSettingOptions(damagedPath), nodeSettingOptionsDefaults);

                string arrayPath = Path.Combine(directory, "array.json");
                File.WriteAllText(arrayPath, "[1, 2, 3]");
                AssertNodeSettingFileDefaults(DiGi.Node.UI.Create.NodeSettingOptions(arrayPath), nodeSettingOptionsDefaults);

                string outOfRangePath = Path.Combine(directory, "outOfRange.json");
                File.WriteAllText(outOfRangePath, "{\"MaxCpuPercent\": 99}");
                AssertNodeSettingFileDefaults(DiGi.Node.UI.Create.NodeSettingOptions(outOfRangePath), nodeSettingOptionsDefaults);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Verifies that a file naming only MaxCpuPercent 50 gives 50 and the default of every other setting.
        /// </summary>
        [Fact]
        public void NodeSettingFile_PartialFileKeepsOtherDefaults()
        {
            string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "settings.json");
                File.WriteAllText(path, "{\"MaxCpuPercent\": 50}");

                NodeSettingOptions nodeSettingOptions = DiGi.Node.UI.Create.NodeSettingOptions(path);
                NodeSettingOptions nodeSettingOptionsDefaults = new();

                Assert.Equal(50, nodeSettingOptions.MaxCpuPercent);
                Assert.Equal(nodeSettingOptionsDefaults.MaxMemoryPercent, nodeSettingOptions.MaxMemoryPercent);
                Assert.Equal(nodeSettingOptionsDefaults.MinFreeMemoryGiB, nodeSettingOptions.MinFreeMemoryGiB);
                Assert.Equal(nodeSettingOptionsDefaults.MaxDataDiskGiB, nodeSettingOptions.MaxDataDiskGiB);
                Assert.Equal(nodeSettingOptionsDefaults.MinFreeDiskGiB, nodeSettingOptions.MinFreeDiskGiB);
                Assert.Equal(nodeSettingOptionsDefaults.PackageCacheGiB, nodeSettingOptions.PackageCacheGiB);
                Assert.Equal(nodeSettingOptionsDefaults.ArtifactCacheGiB, nodeSettingOptions.ArtifactCacheGiB);
                Assert.Equal(nodeSettingOptionsDefaults.MaxConcurrentJobs, nodeSettingOptions.MaxConcurrentJobs);
                Assert.Equal(nodeSettingOptionsDefaults.IdleMinutes, nodeSettingOptions.IdleMinutes);
                Assert.Equal(nodeSettingOptionsDefaults.InUseCpuPercent, nodeSettingOptions.InUseCpuPercent);
                Assert.Equal(nodeSettingOptionsDefaults.StopOnBatteryPercent, nodeSettingOptions.StopOnBatteryPercent);
                Assert.Equal(nodeSettingOptionsDefaults.LogDays, nodeSettingOptions.LogDays);
                Assert.Equal(nodeSettingOptionsDefaults.StartWithWindows, nodeSettingOptions.StartWithWindows);
                Assert.Equal(nodeSettingOptionsDefaults.OnlyWhenIdle, nodeSettingOptions.OnlyWhenIdle);
                Assert.Equal(nodeSettingOptionsDefaults.Paused, nodeSettingOptions.Paused);
                Assert.Equal(nodeSettingOptionsDefaults.AutoApproveOwnScripts, nodeSettingOptions.AutoApproveOwnScripts);
                Assert.Equal(nodeSettingOptionsDefaults.AcceptSharedJobs, nodeSettingOptions.AcceptSharedJobs);
                Assert.Equal(nodeSettingOptionsDefaults.OwnerJobsFirst, nodeSettingOptions.OwnerJobsFirst);
                Assert.Equal(nodeSettingOptionsDefaults.RunOnBattery, nodeSettingOptions.RunOnBattery);
                Assert.Equal(nodeSettingOptionsDefaults.KeepAwakeWhileRunning, nodeSettingOptions.KeepAwakeWhileRunning);
                Assert.Equal(nodeSettingOptionsDefaults.UpdateWhenIdle, nodeSettingOptions.UpdateWhenIdle);
                Assert.Equal(nodeSettingOptionsDefaults.QuietWhileWorking, nodeSettingOptions.QuietWhileWorking);
                Assert.Equal(nodeSettingOptionsDefaults.DisplayName, nodeSettingOptions.DisplayName);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Verifies that settings breaking a rule are not written: Write returns false and an existing file keeps its old content.
        /// </summary>
        [Fact]
        public void NodeSettingFile_InvalidSettingsAreNotWritten()
        {
            string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "settings.json");

                NodeSettingOptions nodeSettingOptionsValid = new();
                Assert.True(nodeSettingOptionsValid.Write(path));
                string oldContent = File.ReadAllText(path);

                NodeSettingOptions nodeSettingOptionsInvalid = new();
                nodeSettingOptionsInvalid.MaxCpuPercent = 99;
                Assert.False(nodeSettingOptionsInvalid.Write(path));

                Assert.Equal(oldContent, File.ReadAllText(path));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Verifies that every setting of the given instance equals the matching default.
        /// </summary>
        /// <param name="nodeSettingOptions">The instance to check.</param>
        /// <param name="nodeSettingOptionsDefaults">The instance holding the defaults.</param>
        private static void AssertNodeSettingFileDefaults(NodeSettingOptions nodeSettingOptions, NodeSettingOptions nodeSettingOptionsDefaults)
        {
            Assert.Equal(nodeSettingOptionsDefaults.DisplayName, nodeSettingOptions.DisplayName);
            Assert.Equal(nodeSettingOptionsDefaults.StartWithWindows, nodeSettingOptions.StartWithWindows);
            Assert.Equal(nodeSettingOptionsDefaults.MaxCpuPercent, nodeSettingOptions.MaxCpuPercent);
            Assert.Equal(nodeSettingOptionsDefaults.MaxMemoryPercent, nodeSettingOptions.MaxMemoryPercent);
            Assert.Equal(nodeSettingOptionsDefaults.MinFreeMemoryGiB, nodeSettingOptions.MinFreeMemoryGiB);
            Assert.Equal(nodeSettingOptionsDefaults.MaxDataDiskGiB, nodeSettingOptions.MaxDataDiskGiB);
            Assert.Equal(nodeSettingOptionsDefaults.MinFreeDiskGiB, nodeSettingOptions.MinFreeDiskGiB);
            Assert.Equal(nodeSettingOptionsDefaults.PackageCacheGiB, nodeSettingOptions.PackageCacheGiB);
            Assert.Equal(nodeSettingOptionsDefaults.ArtifactCacheGiB, nodeSettingOptions.ArtifactCacheGiB);
            Assert.Equal(nodeSettingOptionsDefaults.MaxConcurrentJobs, nodeSettingOptions.MaxConcurrentJobs);
            Assert.Equal(nodeSettingOptionsDefaults.OnlyWhenIdle, nodeSettingOptions.OnlyWhenIdle);
            Assert.Equal(nodeSettingOptionsDefaults.IdleMinutes, nodeSettingOptions.IdleMinutes);
            Assert.Equal(nodeSettingOptionsDefaults.InUseCpuPercent, nodeSettingOptions.InUseCpuPercent);
            Assert.Equal(nodeSettingOptionsDefaults.Paused, nodeSettingOptions.Paused);
            Assert.Equal(nodeSettingOptionsDefaults.AutoApproveOwnScripts, nodeSettingOptions.AutoApproveOwnScripts);
            Assert.Equal(nodeSettingOptionsDefaults.AcceptSharedJobs, nodeSettingOptions.AcceptSharedJobs);
            Assert.Equal(nodeSettingOptionsDefaults.OwnerJobsFirst, nodeSettingOptions.OwnerJobsFirst);
            Assert.Equal(nodeSettingOptionsDefaults.RunOnBattery, nodeSettingOptions.RunOnBattery);
            Assert.Equal(nodeSettingOptionsDefaults.StopOnBatteryPercent, nodeSettingOptions.StopOnBatteryPercent);
            Assert.Equal(nodeSettingOptionsDefaults.KeepAwakeWhileRunning, nodeSettingOptions.KeepAwakeWhileRunning);
            Assert.Equal(nodeSettingOptionsDefaults.UpdateWhenIdle, nodeSettingOptions.UpdateWhenIdle);
            Assert.Equal(nodeSettingOptionsDefaults.QuietWhileWorking, nodeSettingOptions.QuietWhileWorking);
            Assert.Equal(nodeSettingOptionsDefaults.LogDays, nodeSettingOptions.LogDays);
        }
    }
}