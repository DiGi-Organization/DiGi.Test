using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        // Every member of the machine holds a value that is not empty, so what survives the copy was let through.
        private static DiGi.Node.Classes.Node FullMachine()
        {
            DateTimeOffset dateTimeOffset = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

            return new DiGi.Node.Classes.Node(
                nodeId,
                7,
                "owner@example.test",
                NodeKeyKind.Software,
                dateTimeOffset,
                "SECRET-MACHINE",
                "Studio workstation",
                "1.2.0",
                "1.1.0",
                1,
                new NodeSpecification(new CpuSpecification("Test CPU", 16, 32, 3000), 65536, [new GpuSpecification("Test GPU", "Vendor", 8192, true)], 100, "SECRET-OS", 26100, dateTimeOffset, "10.0.1", true, new BenchmarkSpecification(2000, 31200, 32, 1, dateTimeOffset)),
                dateTimeOffset,
                new NodeBudget(16, 32768, 50, 8),
                75,
                true,
                true,
                10,
                16384,
                48000,
                20,
                true,
                NodeState.Busy,
                NodeBusyReason.Undefined,
                true,
                true,
                dateTimeOffset,
                dateTimeOffset,
                dateTimeOffset,
                dateTimeOffset);
        }

        /// <summary>
        /// Verifies that a member gets what 15 §7 allows: the name, status input, tray version and the hardware that chooses a machine.
        /// </summary>
        [Fact]
        public void MemberView_KeepsWhatChoosesAMachine()
        {
            DiGi.Node.Classes.Node node = FullMachine();

            DiGi.Node.Classes.Node? node_Member = node.MemberView();

            Assert.NotNull(node_Member);
            Assert.NotSame(node, node_Member);
            Assert.Equal(nodeId, node_Member.Id);
            Assert.Equal("Studio workstation", node_Member.DisplayName);
            Assert.Equal("1.2.0", node_Member.AppVersion);
            Assert.Equal(1, node_Member.RuntimeApi);
            Assert.Equal(NodeState.Busy, node_Member.State);
            Assert.Equal(75, node_Member.MaxCpuPercent);
            Assert.Equal(48000, node_Member.DownKbps);

            NodeSpecification nodeSpecification = node_Member.Specification!;
            Assert.Equal("Test CPU", nodeSpecification.Cpu!.Model);
            Assert.Equal(65536, nodeSpecification.MemoryMiB);
            Assert.Equal(8192, Assert.Single(nodeSpecification.Gpus!).DedicatedMemoryMiB);
            Assert.Equal(100, nodeSpecification.FreeDiskGiB);
            Assert.True(nodeSpecification.HasBattery);
            Assert.Equal(31200, nodeSpecification.Benchmark!.MultiThread);
            Assert.Null(nodeSpecification.Benchmark.MeasuredAt);

            Assert.Null(((DiGi.Node.Classes.Node?)null).MemberView());
        }

        /// <summary>
        /// Verifies that nothing else survives: every other member of the copy is empty in its JSON, no hidden text is left in it, and the machine copied from is unchanged.
        /// </summary>
        [Fact]
        public void MemberView_RemovesEverythingElse()
        {
            DiGi.Node.Classes.Node node = FullMachine();
            JsonObject jsonObject_Before = node.ToJsonObject()!;

            DiGi.Node.Classes.Node node_Member = node.MemberView()!;
            JsonObject jsonObject = node_Member.ToJsonObject()!;

            HashSet<string> names_Allowed = ["_type", "Id", "DisplayName", "AppVersion", "RuntimeApi", "Specification", "MaxCpuPercent", "DownKbps", "State"];
            List<string> names_Leaked = [.. jsonObject.Where(x => !names_Allowed.Contains(x.Key) && x.Value is not null && x.Value.ToJsonString() is not ("0" or "false" or "null")).Select(x => x.Key)];
            Assert.Empty(names_Leaked);

            string text = jsonObject.ToJsonString();
            foreach (string text_Hidden in new string[] { "SECRET-MACHINE", "SECRET-OS", "owner@example.test", "10.0.1", "26100" })
            {
                Assert.DoesNotContain(text_Hidden, text);
            }

            JsonObject jsonObject_Specification = jsonObject["Specification"]!.AsObject();
            foreach (string name in new string[] { "OsVersion", "OsBuild", "OsUpdatedAt", "DotNetRuntime" })
            {
                Assert.Null(jsonObject_Specification[name]);
            }

            Assert.Null(node_Member.CpuPercent);
            Assert.Null(node_Member.AvailableMemoryMiB);
            Assert.Null(node_Member.RttMs);
            Assert.Null(node_Member.LastSeenAt);
            Assert.Null(node_Member.CreatedAt);
            Assert.Null(node_Member.Budget);
            Assert.Null(node_Member.OnBattery);
            Assert.Null(node_Member.SandboxOk);

            Assert.Equal(jsonObject_Before.ToJsonString(), node.ToJsonObject()!.ToJsonString());
        }
    }
}
