using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    // The operator alarms of 17 §3.6 (D92): one row in node.alarm, one event for each operator, raised once and again only after it was over.
    public partial class Facts
    {
        private static JsonObject AlarmData(string text = "free space is below the floor", string step = "storage")
        {
            return new JsonObject { ["alarm"] = text, ["step"] = step };
        }

        private static NodeUser AlarmUser()
        {
            int userId = Random.Shared.Next(1_000_000, int.MaxValue);
            return new NodeUser(userId, $"alarm-fact-{userId}@example.test");
        }

        /// <summary>
        /// Verifies that an alarm is raised once: the second raise of the same key while it is open stores nothing and tells nobody, and a second key is an alarm of its own.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAlarm_RaisedOnce_NeverDuplicated()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = AlarmUser();

            NodeAlarmRaiseResult nodeAlarmRaiseResult_1 = await npgsqlConnection.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Warning, AlarmData(), [nodeUser]);
            Assert.Equal((NodeTransitionOutcome.Done, 1), (nodeAlarmRaiseResult_1.Outcome, nodeAlarmRaiseResult_1.EventCount));

            // Again, and from a second connection at the same time: nothing is stored and nobody is told again.
            await using NpgsqlConnection npgsqlConnection_Other = await OpenAsync(RequiredNodeConnectionData());
            NodeAlarmRaiseResult[] nodeAlarmRaiseResults = await Task.WhenAll(
                npgsqlConnection.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Warning, AlarmData(), [nodeUser]),
                npgsqlConnection_Other.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Security, AlarmData(), [nodeUser]));
            Assert.All(nodeAlarmRaiseResults, x => Assert.Equal((NodeTransitionOutcome.Repeated, 0), (x.Outcome, x.EventCount)));

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Alarm}"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Event} WHERE type = {(int)NodeEventType.OperatorAlarm}"));

            // Another key is another alarm.
            NodeAlarmRaiseResult nodeAlarmRaiseResult_2 = await npgsqlConnection.RaiseNodeAlarmAsync("fact.two", NodeEventSeverity.Security, AlarmData("a machine got its third dispute", "machine"), [nodeUser]);
            Assert.Equal(NodeTransitionOutcome.Done, nodeAlarmRaiseResult_2.Outcome);
            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Alarm} WHERE over_at IS NULL"));
        }

        /// <summary>
        /// Verifies that an alarm is raised again only after it was over: closing ends the open alarm and no other, ending it twice changes nothing, and the same key then makes a new alarm and tells the operators again, while the first stays in the list.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAlarm_RaisedAgain_OnlyAfterOver()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = AlarmUser();

            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Warning, AlarmData(), [nodeUser])).Outcome);
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.RaiseNodeAlarmAsync("fact.other", NodeEventSeverity.Warning, AlarmData(), [nodeUser])).Outcome);
            Assert.Equal(NodeTransitionOutcome.Repeated, (await npgsqlConnection.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Warning, AlarmData(), [nodeUser])).Outcome);

            Assert.Equal(1, await npgsqlConnection.CloseNodeAlarmAsync("fact.one"));
            Assert.Equal(0, await npgsqlConnection.CloseNodeAlarmAsync("fact.one"));
            Assert.Equal(0, await npgsqlConnection.CloseNodeAlarmAsync("fact.unknown"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Alarm} WHERE over_at IS NULL"));

            NodeAlarmRaiseResult nodeAlarmRaiseResult = await npgsqlConnection.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Warning, AlarmData(), [nodeUser]);
            Assert.Equal((NodeTransitionOutcome.Done, 1), (nodeAlarmRaiseResult.Outcome, nodeAlarmRaiseResult.EventCount));

            Assert.Equal("3", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Alarm}"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Alarm} WHERE key = 'fact.one' AND over_at IS NOT NULL"));
            Assert.Equal("3", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Event} WHERE type = {(int)NodeEventType.OperatorAlarm}"));

            Assert.Equal(-1, await npgsqlConnection.CloseNodeAlarmAsync(" "));
            Assert.Equal(-1, await ((NpgsqlConnection?)null).CloseNodeAlarmAsync("fact.one"));
        }

        /// <summary>
        /// Verifies that the event goes to every account given and to nobody else, once for an account listed twice, in the category Operator with the severity of the alarm, and that the event of another type or of another account is not touched.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAlarm_Event_EveryOperatorAndNobodyElse()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser_1 = AlarmUser();
            NodeUser nodeUser_2 = AlarmUser();
            NodeUser nodeUser_Other = AlarmUser();

            NodeAlarmRaiseResult nodeAlarmRaiseResult = await npgsqlConnection.RaiseNodeAlarmAsync("fact.security", NodeEventSeverity.Security, AlarmData("the pairing budget of all addresses is used up", "pairing"), [nodeUser_1, nodeUser_2, nodeUser_1, null!]);
            Assert.Equal((NodeTransitionOutcome.Done, 2), (nodeAlarmRaiseResult.Outcome, nodeAlarmRaiseResult.EventCount));

            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Event}"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Event} WHERE recipient_user_id = {nodeUser_Other.UserId}"));
            foreach (NodeUser nodeUser in new[] { nodeUser_1, nodeUser_2 })
            {
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Event} WHERE recipient_user_id = {nodeUser.UserId} AND type = {(int)NodeEventType.OperatorAlarm} AND severity = {(int)NodeEventSeverity.Security} AND actor = {(int)NodeEventActor.System} AND recipient_email = '{nodeUser.Email}'"));
            }

            NodeEventsResult? nodeEventsResult = await DiGi.Node.PostgreSQL.Query.NodeUserEventsAsync(npgsqlConnection, nodeUser_1.UserId);
            NodeEvent nodeEvent = Assert.Single(nodeEventsResult!.NodeEvents!);
            Assert.Equal(NodeEventType.OperatorAlarm, nodeEvent.Type);
            Assert.Equal(NodeEventCategory.Operator, DiGi.Node.Query.NodeEventCategory(nodeEvent.Type, nodeEvent.Severity));
            Assert.Equal("Operator alarm: the pairing budget of all addresses is used up.", DiGi.Node.Query.NodeEventText(nodeEvent.Type, nodeEvent.DataJson));
        }

        /// <summary>
        /// Verifies that without accounts no event is written and the alarm is stored: nobody is told, and only the log has it.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAlarm_NoOperators_NoEvent()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            foreach (IEnumerable<NodeUser>? nodeUsers in new IEnumerable<NodeUser>?[] { null, [], new NodeUser?[] { null }.Cast<NodeUser>() })
            {
                NodeAlarmRaiseResult nodeAlarmRaiseResult = await npgsqlConnection.RaiseNodeAlarmAsync("fact.nobody", NodeEventSeverity.Warning, AlarmData(), nodeUsers);
                Assert.Equal(NodeTransitionOutcome.Done, nodeAlarmRaiseResult.Outcome);
                Assert.Equal(0, nodeAlarmRaiseResult.EventCount);
                Assert.Equal(1, await npgsqlConnection.CloseNodeAlarmAsync("fact.nobody"));
            }

            Assert.Equal("3", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Alarm}"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Event}"));
        }

        /// <summary>
        /// Verifies that the data of an alarm is held to its form: a missing or blank text, a nested value (where an input, a result or a log could hide), a long value, a key that is blank or too long, an undefined severity and no connection store nothing and tell nobody.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAlarm_Invalid_NothingStored()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = AlarmUser();

            (string? Key, NodeEventSeverity Severity, JsonObject? Data)[] cases =
            [
                ("fact.invalid", NodeEventSeverity.Warning, null),
                ("fact.invalid", NodeEventSeverity.Warning, []),
                ("fact.invalid", NodeEventSeverity.Warning, new JsonObject { ["step"] = "storage" }),
                ("fact.invalid", NodeEventSeverity.Warning, new JsonObject { ["alarm"] = " " }),
                ("fact.invalid", NodeEventSeverity.Warning, new JsonObject { ["alarm"] = "text", ["input"] = new JsonObject { ["Floors"] = 3 } }),
                ("fact.invalid", NodeEventSeverity.Warning, new JsonObject { ["alarm"] = "text", ["log"] = new JsonArray("line") }),
                ("fact.invalid", NodeEventSeverity.Warning, new JsonObject { ["alarm"] = "text", ["result"] = new string('x', 201) }),
                ("fact.invalid", NodeEventSeverity.Warning, new JsonObject { ["alarm"] = "text", ["missing"] = null }),
                (null, NodeEventSeverity.Warning, AlarmData()),
                (" ", NodeEventSeverity.Warning, AlarmData()),
                (new string('k', 101), NodeEventSeverity.Warning, AlarmData()),
                ("fact.invalid", NodeEventSeverity.Undefined, AlarmData()),
                ("fact.invalid", (NodeEventSeverity)99, AlarmData()),
            ];

            foreach ((string? key, NodeEventSeverity nodeEventSeverity, JsonObject? data) in cases)
            {
                NodeAlarmRaiseResult nodeAlarmRaiseResult = await npgsqlConnection.RaiseNodeAlarmAsync(key, nodeEventSeverity, data, [nodeUser]);
                Assert.True(nodeAlarmRaiseResult.Outcome == NodeTransitionOutcome.Invalid, $"{key} {nodeEventSeverity} {data?.ToJsonString()}: {nodeAlarmRaiseResult.Outcome}");
            }

            Assert.Equal(NodeTransitionOutcome.Undefined, (await ((NpgsqlConnection?)null).RaiseNodeAlarmAsync("fact.invalid", NodeEventSeverity.Warning, AlarmData(), [nodeUser])).Outcome);
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Alarm}"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Event}"));
        }

        /// <summary>
        /// Verifies that the alarm is written together with its events: when an event cannot be written the alarm is not stored either, so the next raise is not taken for a repeat.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAlarm_SameTransactionAsEvents()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            NodeUser nodeUser = AlarmUser();

            await ExecuteAsync(npgsqlConnection,
                "CREATE OR REPLACE FUNCTION node.fact_refuse_event() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'fact'; END $$; " +
                $"CREATE TRIGGER fact_refuse_event BEFORE INSERT ON {TableName.Event} FOR EACH ROW EXECUTE FUNCTION node.fact_refuse_event();");

            try
            {
                await Assert.ThrowsAsync<PostgresException>(() => npgsqlConnection.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Warning, AlarmData(), [nodeUser]));
            }
            finally
            {
                await ExecuteAsync(npgsqlConnection, $"DROP TRIGGER fact_refuse_event ON {TableName.Event}; DROP FUNCTION node.fact_refuse_event();");
            }

            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM {TableName.Alarm}"));
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Warning, AlarmData(), [nodeUser])).Outcome);
        }

        /// <summary>
        /// Verifies the list of the operator: the open alarms however old, and the ones that were over within the last 90 days, the newest raised first, with the values that were stored; an alarm that was over 91 days ago is left out.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAlarms_OpenAndLast90Days()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Assert.Empty((await DiGi.Node.PostgreSQL.Query.NodeAlarmsAsync(npgsqlConnection))!);
            Assert.Null(await DiGi.Node.PostgreSQL.Query.NodeAlarmsAsync(null));

            foreach ((string key, NodeEventSeverity severity) in new[] { ("fact.open_old", NodeEventSeverity.Warning), ("fact.over_recent", NodeEventSeverity.Security), ("fact.over_edge", NodeEventSeverity.Warning), ("fact.over_old", NodeEventSeverity.Warning), ("fact.open_new", NodeEventSeverity.Decision) })
            {
                Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.RaiseNodeAlarmAsync(key, severity, AlarmData($"{key} text", "storage"))).Outcome);
            }

            await ExecuteAsync(npgsqlConnection, $@"
                UPDATE {TableName.Alarm} SET raised_at = now() - interval '200 days' WHERE key = 'fact.open_old';
                UPDATE {TableName.Alarm} SET raised_at = now() - interval '10 days', over_at = now() - interval '5 days' WHERE key = 'fact.over_recent';
                UPDATE {TableName.Alarm} SET raised_at = now() - interval '120 days', over_at = now() - interval '89 days' WHERE key = 'fact.over_edge';
                UPDATE {TableName.Alarm} SET raised_at = now() - interval '150 days', over_at = now() - interval '91 days' WHERE key = 'fact.over_old';
                UPDATE {TableName.Alarm} SET raised_at = now() - interval '1 minute' WHERE key = 'fact.open_new';");

            List<NodeAlarm> nodeAlarms = (await DiGi.Node.PostgreSQL.Query.NodeAlarmsAsync(npgsqlConnection))!;
            Assert.Equal(["fact.open_new", "fact.over_recent", "fact.over_edge", "fact.open_old"], nodeAlarms.Select(x => x.Key));

            NodeAlarm nodeAlarm_Recent = nodeAlarms.First(x => x.Key == "fact.over_recent");
            Assert.Equal(NodeEventSeverity.Security, nodeAlarm_Recent.Severity);
            Assert.NotNull(nodeAlarm_Recent.RaisedAt);
            Assert.NotNull(nodeAlarm_Recent.OverAt);
            Assert.Null(nodeAlarms.First(x => x.Key == "fact.open_old").OverAt);

            JsonObject jsonObject = (JsonObject)JsonNode.Parse(nodeAlarm_Recent.DataJson!)!;
            Assert.Equal(["alarm", "step"], jsonObject.Select(x => x.Key).Order());
            Assert.Equal("fact.over_recent text", jsonObject["alarm"]!.GetValue<string>());
        }

        /// <summary>
        /// Verifies that a database made before the alarms existed gets the table: a complete schema without <c>node.alarm</c> is not taken for complete, and one run adds the table and its indexes, with the unique index that allows one open alarm for each key.
        /// </summary>
        [MediumSkippableFact]
        public async Task Tables_WithoutAlarm_AddsAlarm()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await ExecuteAsync(npgsqlConnection, $"DROP TABLE {TableName.Alarm};");
            Assert.Equal(string.Empty, await ScalarAsync(npgsqlConnection, $"SELECT to_regclass('{TableName.Alarm}')::text"));

            Assert.True(await DiGi.Node.PostgreSQL.Create.TablesAsync(npgsqlConnection));
            Assert.Equal(TableName.Alarm, await ScalarAsync(npgsqlConnection, $"SELECT to_regclass('{TableName.Alarm}')::text"));
            Assert.Equal($"node.{IndexName.AlarmOpen}", await ScalarAsync(npgsqlConnection, $"SELECT to_regclass('node.{IndexName.AlarmOpen}')::text"));
            Assert.Equal($"node.{IndexName.AlarmRaised}", await ScalarAsync(npgsqlConnection, $"SELECT to_regclass('node.{IndexName.AlarmRaised}')::text"));
            Assert.Equal("True", await ScalarAsync(npgsqlConnection, $"SELECT indisunique FROM pg_index WHERE indexrelid = 'node.{IndexName.AlarmOpen}'::regclass"));

            // The raise works on the table that was just added, and a connection that never ran the setup still finds it.
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.RaiseNodeAlarmAsync("fact.one", NodeEventSeverity.Warning, AlarmData())).Outcome);
        }
    }
}
