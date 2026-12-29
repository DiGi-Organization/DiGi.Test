using DiGi.GIS.PostgreSQL.Classes;
using DiGi.GIS.PostgreSQL.Solar.Enums;
using System.Collections.Generic;
using System.Linq;

namespace DiGi.GIS.PostgreSQL.Solar.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies how stored input hashes compare with that of today: none is missing, one that matches is up to date whatever else is stored, nothing to compare is of unknown age and not changed (DiGi.Node#23).
        /// </summary>
        [Fact]
        public void Query_SolarRadiationState()
        {
            Assert.Equal(BuildingSolarRadiationState.Missing, ((List<string?>?)null).SolarRadiationState("a"));
            Assert.Equal(BuildingSolarRadiationState.Missing, new List<string?>().SolarRadiationState("a"));
            Assert.Equal(BuildingSolarRadiationState.UpToDate, new List<string?>() { "b", null, "a" }.SolarRadiationState("a"));
            Assert.Equal(BuildingSolarRadiationState.UnknownAge, new List<string?>() { null, null }.SolarRadiationState("a"));
            Assert.Equal(BuildingSolarRadiationState.UnknownAge, new List<string?>() { "a" }.SolarRadiationState(null));
            Assert.Equal(BuildingSolarRadiationState.Changed, new List<string?>() { "b" }.SolarRadiationState("a"));
            Assert.Equal(BuildingSolarRadiationState.Changed, new List<string?>() { null, "b" }.SolarRadiationState("a"));
        }

        /// <summary>
        /// Verifies which radii are solved again when only what is missing or changed is taken, from a comparison and, for a count, without one (DiGi.Node#23).
        /// </summary>
        [Fact]
        public void Query_PendingSolarRadii()
        {
            Dictionary<string, Dictionary<double, BuildingSolarRadiationState>> states = new()
            {
                ["a"] = new() { [50] = BuildingSolarRadiationState.Missing, [0] = BuildingSolarRadiationState.Changed },
                ["b"] = new() { [0] = BuildingSolarRadiationState.UpToDate, [50] = BuildingSolarRadiationState.UnknownAge },
                ["c"] = new() { [0] = BuildingSolarRadiationState.UpToDate, [50] = BuildingSolarRadiationState.UpToDate },
            };

            Assert.Equal("a=0,50", Text(states.PendingSolarRadii(false)));
            Assert.Equal("a=0,50 b=50", Text(states.PendingSolarRadii(true)));
            Assert.Null(((Dictionary<string, Dictionary<double, BuildingSolarRadiationState>>?)null).PendingSolarRadii(true));

            Dictionary<(string Reference, double Radius), List<string?>> inputHashes = new()
            {
                [("a", 0)] = ["x"],
                [("b", 0)] = [null],
                [("b", 50)] = [null],
            };
            Building2DCentroid[] building2DCentroids = [new() { Reference = "a" }, new() { Reference = "b" }, new()];

            // Every result with a hash may have changed; one without only counts when unknown age is asked for.
            Assert.Equal("a=0,50", Text(inputHashes.PendingSolarRadii(building2DCentroids, [0, 50], false)));
            Assert.Equal("a=0,50 b=0,50", Text(inputHashes.PendingSolarRadii(building2DCentroids, [0, 50], true)));

            static string Text(Dictionary<string, List<double>>? radii)
            {
                return string.Join(" ", radii!.OrderBy(x => x.Key).Select(x => $"{x.Key}={string.Join(",", x.Value)}"));
            }
        }
    }
}
