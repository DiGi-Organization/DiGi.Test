using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the strict reading of a map file: the declared columns in their order, numbers in invariant culture, no other column, no building outside the job's input or named twice, a bounded line and a bounded number of rows (DiGi.Node#24).
        /// </summary>
        [Fact]
        public void NodeMapRows()
        {
            List<string> columns = ["irradiation", "change"];
            const string header = "countyId,reference,irradiation,change\n";
            HashSet<(int CountyId, string Reference)> keys = [(1, "a"), (2, "a"), (1, "b")];

            List<NodeMapRow>? Read(string text, string? column = null, int rowCountMax = 10) => Create.NodeMapRows(new StringReader(text), columns, column, keys, rowCountMax, out string? _);
            string? Message(string text, string? column = null, int rowCountMax = 10)
            {
                Assert.Null(Create.NodeMapRows(new StringReader(text), columns, column, keys, rowCountMax, out string? message));
                return message;
            }

            // A reference that repeats in another county is another building.
            List<NodeMapRow> nodeMapRows = Read(header + "1,a,1.5,-2\n2,a,3e2,0\n")!;
            Assert.Equal([(1, "a", 1.5), (2, "a", 300.0)], nodeMapRows.Select(x => (x.CountyId, x.Reference!, x.Value!.Value)));
            Assert.Equal([-2.0, 0.0], Read(header.Replace("\n", "\r\n") + "1,a,1.5,-2\r\n2,a,3,0", "change")!.Select(x => x.Value!.Value));
            Assert.Empty(Read(header)!);

            foreach (string text in new[] { "countyId,reference,change,irradiation\n", "countyId,reference,irradiation\n", "countyId,reference,irradiation,change,more\n", "reference,countyId,irradiation,change\n", "1,a,1,1\n" })
            {
                Assert.Contains("header", Message(text));
            }

            Assert.Contains("empty", Message(string.Empty));
            Assert.Contains("4 cells", Message(header + "1,a,1,1,1\n"));
            Assert.Contains("4 cells", Message(header + "1,a,1\n"));
            Assert.Contains("4 cells", Message(header + "1,a,1,5,1\n"));
            Assert.Contains("4 cells", Message(header + "1,a,1,1\n\n1,b,1,1\n"));
            foreach (string value in new[] { "", "x", "NaN", "Infinity", "1e999", " 1", "1 000" })
            {
                Assert.Contains("not a number", Message(header + $"1,a,{value},1\n"));
                Assert.Contains("not a number", Message(header + $"1,a,1,{value}\n"));
            }

            foreach (string key in new[] { "x,a", "1.0,a", "1,", "1, ", "1,\"a\"" })
            {
                Assert.Contains("county part and reference", Message(header + key + ",1,1\n"));
            }

            Assert.Contains("not in the job's input", Message(header + "2,b,1,1\n"));
            Assert.Contains("second time", Message(header + "1,a,1,1\n1,a,2,2\n"));
            Assert.Contains("too long", Message(header + "1," + new string('a', Constants.Limit.MapLineCharacters) + ",1,1\n"));
            Assert.Contains("more than 1 rows", Message(header + "1,a,1,1\n1,b,1,1\n", null, 1));
            Assert.Contains("no value 'other'", Message(header, "other"));

            StringBuilder stringBuilder = new("countyId,reference,irradiation\n");
            for (int i = 0; i <= Constants.Limit.MapRows; i++)
            {
                stringBuilder.Append("1,").Append(i).Append(",1\n");
            }

            Assert.Null(Create.NodeMapRows(new StringReader(stringBuilder.ToString()), ["irradiation"], null, null, Constants.Limit.MapRows, out string? message_Rows));
            Assert.Contains("more than 1000000 rows", message_Rows);
        }

        /// <summary>
        /// Verifies that the maps of a workflow's steps declare at most 10 values together, a column of the same name counted once (DiGi.Node#24).
        /// </summary>
        [Fact]
        public void NodeWorkflowErrors_MapValues()
        {
            static PackageManifest Solver(string name, int first, int count)
            {
                PackageMap packageMap = new("map", Enumerable.Range(first, count).Select(x => new PackageMapValue(string.Concat("value", (char)('A' + x)), "Label", null, PackageMapScale.Sequential)));
                return new PackageManifest(name, "1.0.0", PackageTrust.System, PackageKind.Step, 1, null, null, null, null, NodeSandboxMode.Undefined, null, null, null, null, null, null, packagePorts_Output: [new PackagePort("map", NodeArtifactKind.File, PackagePortCount.One, null, ["text/csv"])], packageMap: packageMap);
            }

            NodeWorkflow nodeWorkflow = new("maps", "1.0.0", null, [new NodeWorkflowStep("first", "first", "1.0.0", null, null, null, false), new NodeWorkflowStep("second", "second", "1.0.0", null, null, null, false)], null);

            bool IsRefused(int first, int count) => Query.NodeWorkflowErrors(nodeWorkflow, [Solver("first", 0, 6), Solver("second", first, count)]).Any(x => x.Contains("more than 10 values", System.StringComparison.Ordinal));

            Assert.False(IsRefused(6, 4));
            Assert.False(IsRefused(0, 6));
            Assert.True(IsRefused(6, 5));
        }
    }
}
