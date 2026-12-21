using System.Linq;
using System.Text.Json.Nodes;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the form the data of an operator alarm must have (17 §3.6, D92): a flat object with a text <c>alarm</c> and names, numbers or booleans, so that a job's input, result or log, which are nested or long, cannot be carried by it.
        /// </summary>
        [Fact]
        public void IsNodeAlarmData_Form()
        {
            Assert.True(new JsonObject { ["alarm"] = "free space is below the floor" }.IsNodeAlarmData());
            Assert.True(new JsonObject { ["alarm"] = "text", ["step"] = "storage", ["count"] = 3, ["flag"] = true, ["ratio"] = 0.5 }.IsNodeAlarmData());
            Assert.True(new JsonObject { ["alarm"] = "text", ["step"] = new string('x', 200) }.IsNodeAlarmData());

            Assert.False(((JsonObject?)null).IsNodeAlarmData());
            Assert.False(new JsonObject().IsNodeAlarmData());
            Assert.False(new JsonObject { ["step"] = "storage" }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = "" }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = "  " }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = 3 }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = null }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = "text", ["input"] = new JsonObject { ["Floors"] = 3 } }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = "text", ["log"] = new JsonArray("line 1", "line 2") }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = "text", ["result"] = new string('x', 201) }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = "text", ["empty"] = null }.IsNodeAlarmData());
            Assert.False(new JsonObject { ["alarm"] = new string('x', 201) }.IsNodeAlarmData());

            JsonObject jsonObject_Large = new() { ["alarm"] = "text" };
            for (int i = 0; i < 30; i++)
            {
                jsonObject_Large[$"name{i}"] = new string('x', 200);
            }

            Assert.True(jsonObject_Large.ToJsonString().Length > 4096);
            Assert.False(jsonObject_Large.IsNodeAlarmData());
        }

        /// <summary>
        /// Verifies that the keys of the operator alarms are text of their own, valid as the key of a stored alarm (at most 100 characters), so one alarm cannot be taken for another.
        /// </summary>
        [Fact]
        public void AlarmKey_Distinct()
        {
            string[] keys = [DiGi.Node.Constants.AlarmKey.PairingBudget, DiGi.Node.Constants.AlarmKey.MinimumVersionIgnored];

            Assert.Equal(keys.Length, keys.Distinct(System.StringComparer.Ordinal).Count());
            Assert.All(keys, x => Assert.InRange(x.Length, 1, 100));
        }
    }
}
