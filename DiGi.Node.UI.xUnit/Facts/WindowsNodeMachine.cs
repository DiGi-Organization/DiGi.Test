using DiGi.Node.Classes;
using DiGi.Node.UI.Classes;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        // No message here may carry what the computer says about itself, beyond counts.

        /// <summary>
        /// Smoke fact on the real Windows, without administrator rights: every value is read, plausible and nothing throws; the update date has no time of day.
        /// </summary>
        [Fact]
        public void WindowsNodeMachine_ReadsThisComputer()
        {
            WindowsNodeMachine windowsNodeMachine = new(Path.GetTempPath());

            NodeSpecification? nodeSpecification = windowsNodeMachine.Specification();
            Assert.NotNull(nodeSpecification);

            CpuSpecification? cpuSpecification = nodeSpecification.Cpu;
            Assert.NotNull(cpuSpecification);
            Assert.False(string.IsNullOrWhiteSpace(cpuSpecification.Model));
            Assert.True(cpuSpecification.BaseClockMHz is > 100 and < 10000);
            Assert.True(cpuSpecification.LogicalProcessors >= System.Environment.ProcessorCount);
            Assert.True(cpuSpecification.PhysicalCores is > 0 && cpuSpecification.PhysicalCores <= cpuSpecification.LogicalProcessors);

            Assert.True(nodeSpecification.MemoryMiB > 1024);
            int? availableMemoryMiB = windowsNodeMachine.AvailableMemoryMiB();
            Assert.True(availableMemoryMiB > 0 && availableMemoryMiB <= nodeSpecification.MemoryMiB);

            int? osBuild = windowsNodeMachine.OsBuild();
            Assert.Equal(System.Environment.OSVersion.Version.Build, osBuild);
            Assert.Equal(osBuild, nodeSpecification.OsBuild);
            Assert.NotNull(nodeSpecification.OsVersion);
            Assert.True(nodeSpecification.OsVersion.StartsWith("Windows 11", StringComparison.Ordinal), "The product is not named Windows 11.");

            // This computer runs the tray, so the check at its start lets it through.
            Assert.False(string.IsNullOrWhiteSpace(Query.InstallationType()));
            Assert.True(Query.IsWindowsSupported(System.Environment.OSVersion.Version, System.Environment.Is64BitOperatingSystem, Query.InstallationType()));

            DateTimeOffset? osUpdatedAt = windowsNodeMachine.OsUpdatedAt();
            Assert.Equal(osUpdatedAt, nodeSpecification.OsUpdatedAt);
            if (osUpdatedAt is DateTimeOffset dateTimeOffset)
            {
                Assert.True(dateTimeOffset.TimeOfDay == TimeSpan.Zero && dateTimeOffset.Offset == TimeSpan.Zero, "The update date carries more than the day.");
                Assert.True(dateTimeOffset > new DateTimeOffset(2021, 10, 1, 0, 0, 0, TimeSpan.Zero) && dateTimeOffset <= DateTimeOffset.UtcNow);
            }

            Assert.True(nodeSpecification.FreeDiskGiB >= 0);
            Assert.Equal(System.Environment.Version.ToString(), nodeSpecification.DotNetRuntime);
            Assert.NotNull(nodeSpecification.HasBattery);
            Assert.Null(nodeSpecification.Benchmark);

            Assert.NotNull(nodeSpecification.Gpus);
            Assert.All(nodeSpecification.Gpus, x =>
            {
                Assert.False(string.IsNullOrWhiteSpace(x.Name));
                Assert.False(string.IsNullOrWhiteSpace(x.Vendor));
                Assert.True(x.DedicatedMemoryMiB is null or > 0);
            });

            TimeSpan? idleTime = windowsNodeMachine.IdleTime();
            Assert.True(idleTime >= TimeSpan.Zero && idleTime < TimeSpan.FromDays(50));

            bool? onBattery = windowsNodeMachine.IsOnBattery();
            if (nodeSpecification.HasBattery == false)
            {
                Assert.False(onBattery);
            }

            // The same computer gives the same specification, so that it is not sent again and again.
            NodeSpecification? nodeSpecification_Again = windowsNodeMachine.Specification();
            Assert.NotNull(nodeSpecification_Again);
            Assert.Equal(nodeSpecification.Gpus.Count, nodeSpecification_Again.Gpus?.Count);
            Assert.True(nodeSpecification.Gpus.Select(x => x.Name).SequenceEqual(nodeSpecification_Again.Gpus!.Select(x => x.Name), StringComparer.Ordinal), "The adapters changed their order.");
            Assert.Equal(cpuSpecification.LogicalProcessors, nodeSpecification_Again.Cpu?.LogicalProcessors);

            // The server hashes what it reads back.
            NodeSpecification nodeSpecification_Read = new(nodeSpecification.ToJsonObject());
            Assert.True(string.Equals(DiGi.Node.Query.SpecificationHash(nodeSpecification), DiGi.Node.Query.SpecificationHash(nodeSpecification_Read), StringComparison.Ordinal), "The hash changed in a round trip.");
        }

        /// <summary>
        /// Verifies that a data folder that names no volume gives no free space instead of an exception.
        /// </summary>
        [Fact]
        public void WindowsNodeMachine_UnusableDataDirectory()
        {
            foreach (string? dataDirectory in new string?[] { null, string.Empty, "  ", "?:\\nothing", "\\\\localhost\\no-such-share\\data" })
            {
                NodeSpecification? nodeSpecification = new WindowsNodeMachine(dataDirectory).Specification();

                Assert.NotNull(nodeSpecification);
                Assert.Null(nodeSpecification.FreeDiskGiB);
            }
        }

        /// <summary>
        /// Verifies the live processor load: none before five seconds passed, then 0-100, and the same value again for an early call.
        /// </summary>
        [MediumFact]
        public async Task WindowsNodeMachine_CpuPercent()
        {
            WindowsNodeMachine windowsNodeMachine = new(null);
            Assert.Null(windowsNodeMachine.CpuPercent());

            await Task.Delay(TimeSpan.FromMilliseconds(5200));

            int? cpuPercent = windowsNodeMachine.CpuPercent();
            Assert.NotNull(cpuPercent);
            Assert.InRange(cpuPercent.Value, 0, 100);
            Assert.Equal(cpuPercent, windowsNodeMachine.CpuPercent());
        }
    }
}
