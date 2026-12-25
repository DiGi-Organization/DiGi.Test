using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Interfaces;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    // The operator alarms of 17 §3.6 (D92) and their route.
    public partial class Facts
    {
        /// <summary>
        /// Proves that <see cref="DiGi.Node.WebAPI.Classes.NodeServiceState"/> queues at most one pending raise per alarm key: while the user directory does not answer, many raises of one key ask it once, and a close followed by a raise is still written, in that order.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeServiceState_OnePendingRaisePerKey()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            using BlockingUserDirectory blockingUserDirectory = new();
            DiGi.Node.WebAPI.Classes.NodeServiceState nodeServiceState = AlarmServiceState(nodeWebAPIHost, blockingUserDirectory);

            const string key = "fact.pending";
            for (int i = 0; i < 50; i++)
            {
                nodeServiceState.RaiseAlarm(key, NodeEventSeverity.Warning, new() { ["alarm"] = "first" });
            }

            await WaitForAsksAsync(blockingUserDirectory, 1);
            nodeServiceState.CloseAlarm(key);
            nodeServiceState.RaiseAlarm(key, NodeEventSeverity.Warning, new() { ["alarm"] = "second" });
            blockingUserDirectory.Release(100);

            await WaitForAsync(npgsqlConnection, $"SELECT count(*) || ',' || count(*) FILTER (WHERE over_at IS NULL) FROM node.alarm WHERE key = '{key}'", "2,1");
            Assert.Equal(2, blockingUserDirectory.Asks);
        }

        /// <summary>
        /// Proves the same bound across a close: a raise that waits behind a close keeps further raises of its key out, also once the raise from before the close has been written.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeServiceState_OnePendingRaisePerKeyAfterAClose()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            using BlockingUserDirectory blockingUserDirectory = new();
            DiGi.Node.WebAPI.Classes.NodeServiceState nodeServiceState = AlarmServiceState(nodeWebAPIHost, blockingUserDirectory);

            const string key = "fact.pending.close";
            nodeServiceState.RaiseAlarm(key, NodeEventSeverity.Warning, new() { ["alarm"] = "first" });
            await WaitForAsksAsync(blockingUserDirectory, 1);
            nodeServiceState.CloseAlarm(key);
            nodeServiceState.RaiseAlarm(key, NodeEventSeverity.Warning, new() { ["alarm"] = "second" });

            // The first raise is written, the second one now waits for the directory.
            blockingUserDirectory.Release(1);
            await WaitForAsksAsync(blockingUserDirectory, 2);
            nodeServiceState.RaiseAlarm(key, NodeEventSeverity.Warning, new() { ["alarm"] = "third" });
            blockingUserDirectory.Release(100);

            await WaitForAsync(npgsqlConnection, $"SELECT count(*) FILTER (WHERE over_at IS NULL) FROM node.alarm WHERE key = '{key}'", "1");
            await Task.Delay(500);
            Assert.Equal(2, blockingUserDirectory.Asks);
        }

        /// <summary>
        /// A service state over a temporary <c>Node.json</c> with one operator, writing to the database of the host.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="userDirectory">The directory the operator is read from.</param>
        /// <returns>The service state.</returns>
        private static DiGi.Node.WebAPI.Classes.NodeServiceState AlarmServiceState(NodeWebAPIHost nodeWebAPIHost, IUserDirectory userDirectory)
        {
            string directory = TemporaryDirectory();
            File.WriteAllText(Path.Combine(directory, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration), "{ \"Enabled\": true, \"OperatorUserIds\": [1] }");
            return new(directory, null, null, nodeWebAPIHost.Converter, userDirectory);
        }

        /// <summary>
        /// Waits until the directory was asked a number of times, at most ten seconds.
        /// </summary>
        /// <param name="blockingUserDirectory">The directory.</param>
        /// <param name="count">The number of asks.</param>
        /// <returns>A task that completes when the directory was asked that often.</returns>
        private static async Task WaitForAsksAsync(BlockingUserDirectory blockingUserDirectory, int count)
        {
            for (int i = 0; i < 1000 && blockingUserDirectory.Asks < count; i++)
            {
                await Task.Delay(10);
            }

            Assert.Equal(count, blockingUserDirectory.Asks);
        }

        /// <summary>
        /// A user directory that answers only when released, the way a user database that hangs does.
        /// </summary>
        private sealed class BlockingUserDirectory : IUserDirectory, IDisposable
        {
            private readonly SemaphoreSlim semaphoreSlim = new(0);

            private int asks;

            public int Asks => Volatile.Read(ref asks);

            public void Release(int count)
            {
                semaphoreSlim.Release(count);
            }

            public void Dispose()
            {
                semaphoreSlim.Dispose();
            }

            public async Task<NodeUserResult?> TryGetUserAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref asks);
                await semaphoreSlim.WaitAsync(cancellationToken);
                return new NodeUserResult(new NodeUser(userId, null));
            }

            public Task<NodeUserResult?> TryGetUserAsync(string? email, int commandTimeout = 30, CancellationToken cancellationToken = default) => Task.FromResult<NodeUserResult?>(new NodeUserResult((NodeUser?)null));

            public Task<List<int>?> ExistingUserIdsAsync(IEnumerable<int>? userIds, int commandTimeout = 30, CancellationToken cancellationToken = default) => Task.FromResult<List<int>?>([]);

            public Task<bool> IsSharedDataWriterAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default) => Task.FromResult(false);

            public Task<List<NodeAccessToken>?> NodeAccessTokensAsync(int? userId = null, int commandTimeout = 30, CancellationToken cancellationToken = default) => Task.FromResult<List<NodeAccessToken>?>([]);
        }

        private static int alarmConfigurationSerial;

        /// <summary>
        /// Proves that <c>node/admin/alarms</c> answers 401 to everything but the exact operator key: a configuration that is off or has no key denies even the key it would hold, a request without the header, with another key, with a blank key, with a user session (also a fresh one), a personal access token, a machine session or a job token is denied, and the key that is configured passes the gate.
        /// <para>The denials need no database. The grant is checked against the database when the test database of D12 is configured and otherwise only that the answer is no 401.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminAlarmsController_KeyGate()
        {
            string key = $"operator-{Guid.NewGuid():N}";

            await using (NodeWebAPIHost nodeWebAPIHost_Off = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(false, key)))
            {
                using HttpResponseMessage httpResponseMessage = await SendAlarmsAsync(nodeWebAPIHost_Off, key);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
            }

            await using (NodeWebAPIHost nodeWebAPIHost_Blank = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, string.Empty)))
            {
                foreach (string? key_Sent in new string?[] { null, string.Empty, " " })
                {
                    using HttpResponseMessage httpResponseMessage = await SendAlarmsAsync(nodeWebAPIHost_Blank, key_Sent);
                    Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
                }
            }

            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();

            List<(string Name, string? Key, string? Token)> requests =
            [
                ("no header", null, null),
                ("a blank key", " ", null),
                ("an empty key", string.Empty, null),
                ("another key", key + "x", null),
                ("a shorter key", key[..^1], null),
                ("the key in upper case", key.ToUpperInvariant(), null),
                ("a fresh user session", null, SessionOf(nodeWebAPIHost, nodeUser)),
                ("a fresh user session and another key", "wrong", SessionOf(nodeWebAPIHost, nodeUser)),
                ("a personal access token", null, nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead)),
                ("a job token", null, "digi_job_" + Guid.NewGuid().ToString("N")),
                ("a node session token", null, "digi_node_" + Guid.NewGuid().ToString("N")),
            ];

            foreach ((string name, string? key_Sent, string? token) in requests)
            {
                using HttpResponseMessage httpResponseMessage = await SendAlarmsAsync(nodeWebAPIHost, key_Sent, token);
                Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized, $"{name}: {(int)httpResponseMessage.StatusCode}");
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.InvalidRequest, (await ReadAsync<NodeErrorResult>(httpResponseMessage, HttpStatusCode.Unauthorized)).Code);
            }

            using HttpResponseMessage httpResponseMessage_Granted = await SendAlarmsAsync(nodeWebAPIHost, key);
            Assert.Equal(nodeWebAPIHost.HasDatabase ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, httpResponseMessage_Granted.StatusCode);

            // The key beside a user session still grants: the key alone decides.
            using HttpResponseMessage httpResponseMessage_Both = await SendAlarmsAsync(nodeWebAPIHost, key, SessionOf(nodeWebAPIHost, nodeUser));
            Assert.Equal(httpResponseMessage_Granted.StatusCode, httpResponseMessage_Both.StatusCode);

            // A real machine session is no key either.
            if (nodeWebAPIHost.HasDatabase)
            {
                await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
                using ECDsa eCDsa = NewNodeKey();
                Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
                string sessionToken_Node = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
                using HttpResponseMessage httpResponseMessage_Node = await SendAlarmsAsync(nodeWebAPIHost, null, sessionToken_Node);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Node.StatusCode);
            }
        }

        /// <summary>
        /// Proves the list of the operator: the open alarms however old and the ones that were over within the last 90 days are listed, newest raised first, with their severity, times and data; one that was over 91 days ago is not; an empty list is an answer; the route answers while the node features are switched off, because the operator needs it then.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminAlarmsController_List()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            using (HttpResponseMessage httpResponseMessage_Empty = await SendAlarmsAsync(nodeWebAPIHost, key))
            {
                Assert.Empty((await ReadAsync<NodeAlarmsResult>(httpResponseMessage_Empty)).NodeAlarms ?? []);
            }

            foreach ((string alarmKey, NodeEventSeverity severity) in new[] { ("fact.open_old", NodeEventSeverity.Warning), ("fact.over_recent", NodeEventSeverity.Security), ("fact.over_old", NodeEventSeverity.Warning), ("fact.open_new", NodeEventSeverity.Decision) })
            {
                Assert.Equal(DiGi.Node.PostgreSQL.Enums.NodeTransitionOutcome.Done, (await nodeWebAPIHost.Converter.RaiseNodeAlarmAsync(alarmKey, severity, new JsonObject { ["alarm"] = $"{alarmKey} text", ["step"] = "storage" })).Outcome);
            }

            await ExecuteAsync(npgsqlConnection, @"
                UPDATE node.alarm SET raised_at = now() - interval '200 days' WHERE key = 'fact.open_old';
                UPDATE node.alarm SET raised_at = now() - interval '10 days', over_at = now() - interval '5 days' WHERE key = 'fact.over_recent';
                UPDATE node.alarm SET raised_at = now() - interval '150 days', over_at = now() - interval '91 days' WHERE key = 'fact.over_old';
                UPDATE node.alarm SET raised_at = now() - interval '1 minute' WHERE key = 'fact.open_new';");

            using (HttpResponseMessage httpResponseMessage = await SendAlarmsAsync(nodeWebAPIHost, key))
            {
                List<NodeAlarm> nodeAlarms = (await ReadAsync<NodeAlarmsResult>(httpResponseMessage)).NodeAlarms!;
                Assert.Equal(["fact.open_new", "fact.over_recent", "fact.open_old"], nodeAlarms.Select(x => x.Key));
                Assert.Equal([NodeEventSeverity.Decision, NodeEventSeverity.Security, NodeEventSeverity.Warning], nodeAlarms.Select(x => x.Severity));
                Assert.Equal([false, true, false], nodeAlarms.Select(x => x.OverAt is not null));
                Assert.All(nodeAlarms, x => Assert.NotNull(x.RaisedAt));
                Assert.Equal("fact.over_recent text", (JsonNode.Parse(nodeAlarms[1].DataJson!) as JsonObject)!["alarm"]!.GetValue<string>());
            }

            // The route belongs to the operator, not to the service: it answers while the node features are off.
            string path = AlarmNodeConfigurationPath();
            try
            {
                await File.WriteAllTextAsync(path, "{ \"Enabled\": false }");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(Interlocked.Increment(ref alarmConfigurationSerial)));
                using HttpResponseMessage httpResponseMessage_Off = await SendAlarmsAsync(nodeWebAPIHost, key);
                Assert.Equal(3, (await ReadAsync<NodeAlarmsResult>(httpResponseMessage_Off)).NodeAlarms!.Count);
            }
            finally
            {
                await RestoreAlarmNodeConfigurationAsync();
            }
        }

        /// <summary>
        /// Proves the alarm of the pairing budget on the real route (17 §3.6, 04 §8): when the budget of all addresses is used up <c>POST node/pairings</c> answers 429 and raises one Security alarm that names the step, with one event for each account of <c>OperatorUserIds</c> and none for another account; a refusal while it is open adds nothing; after it was over the next refusal raises it again; and an alarm that cannot be written (the event is refused by the database) leaves the answer a 429 and is not latched as open.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingController_BudgetAlarm()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser_1 = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_2 = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();

            try
            {
                await WriteAlarmNodeConfigurationAsync($"\"OperatorUserIds\": [{nodeUser_1.UserId}, {nodeUser_2.UserId}]");

                // Every address of the budget but the one of the request is used up.
                for (int i = 0; i < DiGi.Node.Constants.Limit.PairingStartsAllAddressesPerHour; i++)
                {
                    Assert.True(nodeWebAPIHost.PairingLimiter.TryStartPairing("budget-" + i, out _));
                }

                using ECDsa eCDsa = NewNodeKey();

                // The database refuses the events: the answer is still the 429 and nothing is left open.
                await ExecuteAsync(npgsqlConnection,
                    "CREATE OR REPLACE FUNCTION node.fact_refuse_event() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'fact'; END $$; " +
                    "CREATE TRIGGER fact_refuse_event BEFORE INSERT ON node.event FOR EACH ROW EXECUTE FUNCTION node.fact_refuse_event();");
                try
                {
                    await AssertBudgetRefusedAsync(nodeWebAPIHost, eCDsa);
                    await Task.Delay(600);
                    Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm"));
                }
                finally
                {
                    await ExecuteAsync(npgsqlConnection, "DROP TRIGGER fact_refuse_event ON node.event; DROP FUNCTION node.fact_refuse_event();");
                }

                // Raised once, whatever the number of refusals.
                await AssertBudgetRefusedAsync(nodeWebAPIHost, eCDsa);
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm", "1");
                await AssertBudgetRefusedAsync(nodeWebAPIHost, eCDsa);
                await AssertBudgetRefusedAsync(nodeWebAPIHost, eCDsa);
                await Task.Delay(600);

                Assert.Equal($"1|{(int)NodeEventSeverity.Security}|1", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws('|', count(*), max(severity), count(*) FILTER (WHERE over_at IS NULL AND key = '{DiGi.Node.Constants.AlarmKey.PairingBudget}')) FROM node.alarm"));
                Assert.Equal("2", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.event"));
                foreach (NodeUser nodeUser in new[] { nodeUser_1, nodeUser_2 })
                {
                    Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser.UserId} AND type = {(int)NodeEventType.OperatorAlarm} AND severity = {(int)NodeEventSeverity.Security}"));
                }

                Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser_Other.UserId}"));

                // The alarm names the step and nothing of a request: not the address, not the key of the machine.
                string data = (await ScalarAsync(npgsqlConnection, "SELECT data::text FROM node.alarm"))!;
                Assert.Equal(["alarm", "step"], (JsonNode.Parse(data) as JsonObject)!.Select(x => x.Key).Order());
                Assert.DoesNotContain(PublicKeyOf(eCDsa), data);
                Assert.Equal("the pairing budget of all addresses is used up", (JsonNode.Parse(data) as JsonObject)!["alarm"]!.GetValue<string>());

                // Again only after it was over.
                Assert.Equal(1, await nodeWebAPIHost.Converter.CloseNodeAlarmAsync(DiGi.Node.Constants.AlarmKey.PairingBudget));
                await AssertBudgetRefusedAsync(nodeWebAPIHost, eCDsa);
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm", "2");
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.event", "4");
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm WHERE over_at IS NULL"));
            }
            finally
            {
                await RestoreAlarmNodeConfigurationAsync();
            }
        }

        /// <summary>
        /// Proves the alarm of an ignored <c>minimumVersion</c> on the real code of the service (17 §3.6, 09 §5.1): a <c>Node.json</c> that asks for a minimum above the newest release raises one Warning alarm when <c>NodeServiceState</c> reads it, that names the step and the two versions and goes to each operator account only; reading it again adds nothing; a valid minimum ends the alarm; and the same mistake afterwards raises it again.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeServiceState_MinimumVersionAlarm()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();

            string directory_Releases = Path.Combine(Path.GetDirectoryName(AlarmNodeConfigurationPath())!, "alarm-releases-fact");
            Directory.CreateDirectory(directory_Releases);
            try
            {
                File.WriteAllText(Path.Combine(directory_Releases, DiGi.Node.WebAPI.Constants.FileName.NodeRelease), Core.Convert.ToSystem_String(new NodeRelease("1.0.0", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 1234, new string('a', 64), "Setup.exe")));
                string text_Configuration(string minimumVersion) => $"\"OperatorUserIds\": [{nodeUser.UserId}], \"ReleasesDirectory\": \"alarm-releases-fact\", \"MinimumVersion\": \"{minimumVersion}\"";

                // A minimum above the newest release: ignored, and told.
                await WriteAlarmNodeConfigurationAsync(text_Configuration("99.0.0"));
                Assert.Null(nodeWebAPIHost.ServiceState.NodeConfiguration.MinimumVersion);
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm", "1");
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.event", "1");

                Assert.Equal($"{DiGi.Node.Constants.AlarmKey.MinimumVersionIgnored}|{(int)NodeEventSeverity.Warning}", await ScalarAsync(npgsqlConnection, "SELECT concat_ws('|', key, severity) FROM node.alarm WHERE over_at IS NULL"));
                Assert.Equal($"1|{nodeUser.UserId}|{(int)NodeEventSeverity.Warning}", await ScalarAsync(npgsqlConnection, $"SELECT concat_ws('|', count(*), max(recipient_user_id), max(severity)) FROM node.event WHERE type = {(int)NodeEventType.OperatorAlarm}"));
                Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser_Other.UserId}"));

                JsonObject data = (JsonObject)JsonNode.Parse((await ScalarAsync(npgsqlConnection, "SELECT data::text FROM node.alarm"))!)!;
                Assert.Equal(["alarm", "minimumVersion", "newestRelease", "step"], data.Select(x => x.Key).Order());
                Assert.Equal(("99.0.0", "1.0.0"), (data["minimumVersion"]!.GetValue<string>(), data["newestRelease"]!.GetValue<string>()));

                // Read again, with the same mistake: still one.
                await WriteAlarmNodeConfigurationAsync(text_Configuration("98.0.0"));
                Assert.Null(nodeWebAPIHost.ServiceState.NodeConfiguration.MinimumVersion);
                await Task.Delay(600);
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm"));
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.event"));

                // A valid minimum ends it.
                await WriteAlarmNodeConfigurationAsync(text_Configuration("1.0.0"));
                Assert.Equal("1.0.0", nodeWebAPIHost.ServiceState.NodeConfiguration.MinimumVersion);
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm WHERE over_at IS NOT NULL", "1");

                // And the mistake afterwards is a new alarm.
                await WriteAlarmNodeConfigurationAsync(text_Configuration("97.0.0"));
                Assert.Equal("1.0.0", nodeWebAPIHost.ServiceState.NodeConfiguration.MinimumVersion);
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm", "2");
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.event", "2");
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm WHERE over_at IS NULL"));
            }
            finally
            {
                await RestoreAlarmNodeConfigurationAsync();
                Directory.Delete(directory_Releases, true);
            }
        }

        /// <summary>
        /// Proves that with no operator accounts an alarm is stored but nobody is told: <c>OperatorUserIds</c> empty or missing writes no event, only the alarm and the server log.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodePairingController_BudgetAlarm_NoOperators()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            using ECDsa eCDsa = NewNodeKey();
            try
            {
                await WriteAlarmNodeConfigurationAsync("\"OperatorUserIds\": []");
                for (int i = 0; i < DiGi.Node.Constants.Limit.PairingStartsAllAddressesPerHour; i++)
                {
                    Assert.True(nodeWebAPIHost.PairingLimiter.TryStartPairing("budget-" + i, out _));
                }

                await AssertBudgetRefusedAsync(nodeWebAPIHost, eCDsa);
                await WaitForAsync(npgsqlConnection, "SELECT count(*) FROM node.alarm", "1");
                await Task.Delay(300);
                Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.event"));
            }
            finally
            {
                await RestoreAlarmNodeConfigurationAsync();
            }
        }

        /// <summary>
        /// Proves that an alarm that cannot be written never fails its caller: the raise answers false and does not throw when the accounts cannot be read, without a database, and for data that is not allowed, and a <c>NodeServiceState</c> that has no database to write to still answers its settings and ignores the impossible minimum.
        /// </summary>
        /// <returns>A task that completes when the fact is verified.</returns>
        [Fact]
        public async Task NodeOperatorAlarm_WriteFailure_NeverThrown()
        {
            JsonObject data = new() { ["alarm"] = "text", ["step"] = "pairing" };
            NodePostgreSQLConverter nodePostgreSQLConverter = new(null);

            Assert.False(await nodePostgreSQLConverter.RaiseNodeOperatorAlarmAsync(null, [1], DiGi.Node.Constants.AlarmKey.PairingBudget, NodeEventSeverity.Security, data));
            Assert.False(await nodePostgreSQLConverter.RaiseNodeOperatorAlarmAsync(new ThrowingUserDirectory(), [1], DiGi.Node.Constants.AlarmKey.PairingBudget, NodeEventSeverity.Security, data));
            Assert.False(await nodePostgreSQLConverter.RaiseNodeOperatorAlarmAsync(null, null, DiGi.Node.Constants.AlarmKey.PairingBudget, NodeEventSeverity.Security, null));
            Assert.False(await ((NodePostgreSQLConverter?)null).RaiseNodeOperatorAlarmAsync(null, [1], DiGi.Node.Constants.AlarmKey.PairingBudget, NodeEventSeverity.Security, data));
            Assert.False(await nodePostgreSQLConverter.CloseNodeOperatorAlarmAsync(DiGi.Node.Constants.AlarmKey.PairingBudget));
            Assert.False(await ((NodePostgreSQLConverter?)null).CloseNodeOperatorAlarmAsync(DiGi.Node.Constants.AlarmKey.PairingBudget));

            // The same through the state of the service: nothing is thrown and the settings are still answered.
            string directory = TemporaryDirectory();
            string directory_Releases = Path.Combine(directory, "releases");
            Directory.CreateDirectory(directory_Releases);
            File.WriteAllText(Path.Combine(directory_Releases, DiGi.Node.WebAPI.Constants.FileName.NodeRelease), Core.Convert.ToSystem_String(new NodeRelease("1.0.0", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), 1234, new string('a', 64), "Setup.exe")));
            File.WriteAllText(Path.Combine(directory, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration), "{ \"Enabled\": true, \"OperatorUserIds\": [1, 2], \"ReleasesDirectory\": \"releases\", \"MinimumVersion\": \"99.0.0\" }");

            foreach (NodeServiceState nodeServiceState in new[] { new NodeServiceState(directory), new NodeServiceState(directory, null, null, nodePostgreSQLConverter, new ThrowingUserDirectory()) })
            {
                Assert.True(nodeServiceState.NodeConfiguration.Enabled);
                Assert.Null(nodeServiceState.NodeConfiguration.MinimumVersion);
                Assert.Equal([1, 2], nodeServiceState.NodeConfiguration.OperatorUserIds);
                nodeServiceState.RaiseAlarm(DiGi.Node.Constants.AlarmKey.PairingBudget, NodeEventSeverity.Security, data);
                nodeServiceState.CloseAlarm(DiGi.Node.Constants.AlarmKey.PairingBudget);
            }

            await Task.Delay(200);
        }

        /// <summary>
        /// Verifies that the budget alarm ends when the budget is free again: the first start of a new process ends what an earlier process told, a refusal by the budget of all addresses opens the end again, a start after the hour has passed answers it once, and a refusal by the limit of one address alone does not.
        /// </summary>
        [Fact]
        public void NodePairingLimiter_ServerLimitEnds()
        {
            TestTimeProvider testTimeProvider = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
            NodePairingLimiter nodePairingLimiter = new(null, testTimeProvider);

            // A new process has a fresh budget, so an alarm of an earlier one is over once a start is accepted.
            Assert.True(nodePairingLimiter.TryStartPairing("addr-0", out _));
            Assert.True(nodePairingLimiter.TryEndServerLimit());
            Assert.False(nodePairingLimiter.TryEndServerLimit());

            // One address alone using up its limit is not the budget of all.
            for (int i = 0; i < DiGi.Node.Constants.Limit.PairingStartsPerAddressPerHour; i++)
            {
                nodePairingLimiter.TryStartPairing("addr-0", out _);
            }

            Assert.False(nodePairingLimiter.TryStartPairing("addr-0", out bool serverLimitReached_Address));
            Assert.False(serverLimitReached_Address);
            Assert.False(nodePairingLimiter.TryEndServerLimit());

            for (int i = 1; nodePairingLimiter.TryStartPairing("addr-" + i, out _); i++)
            {
            }

            Assert.False(nodePairingLimiter.TryEndServerLimit());
            Assert.False(nodePairingLimiter.TryStartPairing("addr-last", out bool serverLimitReached));
            Assert.True(serverLimitReached);
            Assert.False(nodePairingLimiter.TryEndServerLimit());

            testTimeProvider.UtcNow = testTimeProvider.UtcNow.AddHours(1).AddSeconds(1);
            Assert.True(nodePairingLimiter.TryStartPairing("addr-late", out _));
            Assert.True(nodePairingLimiter.TryEndServerLimit());
            Assert.False(nodePairingLimiter.TryEndServerLimit());
        }

        /// <summary>
        /// Gets the path of <c>Node.json</c> beside the extension assembly, where <c>NodeServiceState</c> of a host reads it.
        /// </summary>
        /// <returns>The path.</returns>
        private static string AlarmNodeConfigurationPath()
        {
            return Path.Combine(Path.GetDirectoryName(typeof(DiGi.Node.WebAPI.Modify).Assembly.Location)!, DiGi.Node.WebAPI.Constants.FileName.NodeConfiguration);
        }

        /// <summary>
        /// Writes <c>Node.json</c> with the service on and the given members, with a write time no earlier file has, so the service reads it again.
        /// </summary>
        /// <param name="members">The members of the object after <c>Enabled</c>, as JSON text.</param>
        /// <returns>A task that completes when the file is written.</returns>
        private static async Task WriteAlarmNodeConfigurationAsync(string members)
        {
            string path = AlarmNodeConfigurationPath();
            await File.WriteAllTextAsync(path, $"{{ \"Enabled\": true, {members} }}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(Interlocked.Increment(ref alarmConfigurationSerial)));
        }

        /// <summary>
        /// Writes the <c>Node.json</c> the hosts of the other facts start from: the service on and nothing else.
        /// </summary>
        /// <returns>A task that completes when the file is written.</returns>
        private static async Task RestoreAlarmNodeConfigurationAsync()
        {
            string path = AlarmNodeConfigurationPath();
            await File.WriteAllTextAsync(path, "{ \"Enabled\": true }");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(Interlocked.Increment(ref alarmConfigurationSerial)));
        }

        /// <summary>
        /// Sends <c>GET node/admin/alarms</c> with the operator key in the header <c>key</c> and a <c>Bearer</c> credential, each only when given.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="key">The operator key, or null for no header.</param>
        /// <param name="token">A <c>Bearer</c> credential to send as well, or null for none.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> SendAlarmsAsync(NodeWebAPIHost nodeWebAPIHost, string? key, string? token = null)
        {
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, "node/admin/alarms");
            if (key is not null)
            {
                httpRequestMessage.Headers.Add("key", key);
            }

            if (token is not null)
            {
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
            }

            return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
        }

        /// <summary>
        /// Starts a pairing and expects the 429 of a limit.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="eCDsa">The key the machine registers.</param>
        /// <returns>A task that completes when the answer is checked.</returns>
        private static async Task AssertBudgetRefusedAsync(NodeWebAPIHost nodeWebAPIHost, ECDsa eCDsa)
        {
            NodePairingRequest nodePairingRequest = new("Laptop", null, null, null, PublicKeyOf(eCDsa), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
            using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.RateLimited, (await ReadAsync<NodeErrorResult>(httpResponseMessage, HttpStatusCode.TooManyRequests)).Code);
        }

        /// <summary>
        /// Waits for the value a query gives, at most ten seconds: an alarm is written in the background.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="commandText">The query.</param>
        /// <param name="expected">The value, as text.</param>
        /// <returns>A task that completes when the value is there; the assertion fails with the last value when it is not.</returns>
        private static async Task WaitForAsync(NpgsqlConnection npgsqlConnection, string commandText, string expected)
        {
            string? actual = null;
            for (int i = 0; i < 100; i++)
            {
                actual = await ScalarAsync(npgsqlConnection, commandText);
                if (actual == expected)
                {
                    return;
                }

                await Task.Delay(100);
            }

            Assert.Equal(expected, actual);
        }

        /// <summary>
        /// A user directory that fails on every call, the way a user database that is down does.
        /// </summary>
        private sealed class ThrowingUserDirectory : IUserDirectory
        {
            public Task<NodeUserResult?> TryGetUserAsync(string? email, int commandTimeout = 30, CancellationToken cancellationToken = default) => throw new InvalidOperationException("fact");

            public Task<NodeUserResult?> TryGetUserAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default) => throw new InvalidOperationException("fact");

            public Task<List<int>?> ExistingUserIdsAsync(IEnumerable<int>? userIds, int commandTimeout = 30, CancellationToken cancellationToken = default) => throw new InvalidOperationException("fact");

            public Task<bool> IsSharedDataWriterAsync(int userId, int commandTimeout = 30, CancellationToken cancellationToken = default) => throw new InvalidOperationException("fact");

            public Task<List<NodeAccessToken>?> NodeAccessTokensAsync(int? userId = null, int commandTimeout = 30, CancellationToken cancellationToken = default) => throw new InvalidOperationException("fact");
        }
    }
}
