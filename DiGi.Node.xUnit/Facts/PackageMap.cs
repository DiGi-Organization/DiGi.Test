using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the round trip and the copy of a map, and that a manifest without one says nothing of it, so that the packages signed before still verify (DiGi.Node#14).
        /// </summary>
        [Fact]
        public void PackageMap_Serialization()
        {
            PackageMap packageMap = new("map", [new PackageMapValue("irradiation", "Solar radiation", "kWh/m²", PackageMapScale.Sequential), new PackageMapValue("change", "Change", null, PackageMapScale.Diverging)]);
            Core.xUnit.Query.SerializationCheck(packageMap);
            Core.xUnit.Query.SerializationCheck(packageMap.Values![0]);

            PackageMap packageMap_Copy = new(packageMap);
            Assert.Equal("map", packageMap_Copy.Output);
            Assert.Equal([("irradiation", "Solar radiation", "kWh/m²", PackageMapScale.Sequential), ("change", "Change", null, PackageMapScale.Diverging)], packageMap_Copy.Values!.Select(x => (x.Column, x.Label, x.Unit, x.Scale)));

            Assert.DoesNotContain("\"Map\"", System.Text.Encoding.UTF8.GetString(Manifest_Map(null, []).ToSystem_Bytes()!));
            PackageManifest packageManifest = Manifest_Map(packageMap, []);
            Core.xUnit.Query.SerializationCheck(packageManifest);
            Assert.Equal(2, new PackageManifest(packageManifest).Map?.Values?.Count);
        }

        /// <summary>
        /// Verifies what a manifest may say of a map: its output is one text/csv file, and it has 1 to 10 values, each with a column of its own, a label and a scale (DiGi.Node#14).
        /// </summary>
        [Fact]
        public void PackageMap_RejectionMessage()
        {
            PackagePort packagePort = new("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"]);
            static PackageMapValue Value(string? column, string? label = "Label", PackageMapScale packageMapScale = PackageMapScale.Sequential) => new(column, label, null, packageMapScale);
            string? Message(PackagePort packagePort_Output, params IEnumerable<PackageMapValue> packageMapValues) => new PackageMap("map", packageMapValues).MapRejectionMessage([packagePort_Output]);

            Assert.Null(((PackageMap?)null).MapRejectionMessage(null));
            Assert.Null(Message(packagePort, Enumerable.Range(0, 10).Select(x => Value(string.Concat("value", (char)('A' + x))))));
            Assert.Contains("more than 10", Message(packagePort, Enumerable.Range(0, 11).Select(x => Value(string.Concat("value", (char)('A' + x))))));
            Assert.Contains("no value", Message(packagePort));

            foreach (PackagePort packagePort_Wrong in new PackagePort[] { new("other", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"]), new("map", NodeArtifactKind.File, PackagePortCount.Many, null, ["text/csv"]), new("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/plain"]), new("map", NodeArtifactKind.Object, PackagePortCount.One, ["A.B"], null) })
            {
                Assert.Contains("names no output", Message(packagePort_Wrong, Value("a")));
            }

            foreach (string? column in new string?[] { null, "", "a b", "A", "countyId", "reference" })
            {
                Assert.Contains("column", Message(packagePort, Value(column)));
            }

            Assert.Contains("column", Message(packagePort, Value("a"), Value("a")));
            Assert.Contains("label", Message(packagePort, Value("a", " ")));
            Assert.Contains("scale", Message(packagePort, Value("a", packageMapScale: PackageMapScale.Undefined)));
            Assert.Contains("scale", Message(packagePort, Value("a", packageMapScale: (PackageMapScale)9)));

            PackageMap packageMap = new("map", [Value("a")]);
            Assert.Contains("names no output", Manifest_Map(packageMap, []).RejectionMessage());
            Assert.Null(Manifest_Map(packageMap, [packagePort]).RejectionMessage());
            Assert.Contains("Only a step", Manifest_Map(packageMap, null, PackageKind.Task).RejectionMessage());
        }

        private static PackageManifest Manifest_Map(PackageMap? packageMap, PackagePort[]? packagePorts, PackageKind packageKind = PackageKind.Step)
        {
            return new PackageManifest(
                "digi.test",
                "1.0.0",
                PackageTrust.System,
                packageKind,
                1,
                "net10.0",
                ["Microsoft.NETCore.App"],
                new PackageEntryPoint("a.dll", "A.Step"),
                null,
                NodeSandboxMode.Lpac,
                null,
                [new PackageFile("lib/a.dll", new string('0', 64), 8)],
                new PackageExecution(true, true, 5, false),
                null,
                null,
                new PackageLimits(60, 512, null, 1),
                packagePorts_Output: packagePorts,
                packageMap: packageMap);
        }
    }
}
