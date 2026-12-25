using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Enums;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the key gate of the operator routes with a table: a missing configuration, a disabled one, a blank configured key, a blank supplied key and any key that is not the exact one deny, and only the exact key of an enabled configuration grants.
        /// </summary>
        /// <param name="enabled">Whether the configuration is enabled.</param>
        /// <param name="key_Configured">The configured key.</param>
        /// <param name="key">The key the request carries.</param>
        /// <param name="expected">The expected answer whether the request is authorized.</param>
        [Theory]
        [InlineData(true, "operator-key", "operator-key", true)]
        [InlineData(true, "operator-key", "Operator-Key", false)]
        [InlineData(true, "operator-key", "operator-ke", false)]
        [InlineData(true, "operator-key", "operator-key ", false)]
        [InlineData(true, "operator-key", "operator-key-longer", false)]
        [InlineData(true, "operator-key", "", false)]
        [InlineData(true, "operator-key", "   ", false)]
        [InlineData(true, "operator-key", null, false)]
        [InlineData(false, "operator-key", "operator-key", false)]
        [InlineData(true, "", "", false)]
        [InlineData(true, "   ", "   ", false)]
        [InlineData(true, null, null, false)]
        [InlineData(true, null, "operator-key", false)]
        [InlineData(false, null, null, false)]
        public void NodeAdminConfiguration_IsAuthorized(bool enabled, string? key_Configured, string? key, bool expected)
        {
            Assert.Equal(expected, new NodeAdminConfiguration(enabled, key_Configured).IsAuthorized(key));
            Assert.False(((NodeAdminConfiguration?)null).IsAuthorized(key));
        }

        /// <summary>
        /// Proves that <c>node/admin/settings</c> answers 401 to everything but the exact operator key, on both methods: a configuration that is off or has no key denies even the key it would hold, a request without the header, with another key, with a user session (also a fresh one), a personal access token or a machine session is denied, and the key that is configured passes the gate.
        /// <para>The denials need no database. The grant is checked against the database when the test database of D12 is configured and otherwise only that the answer is no 401.</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminSettingsController_KeyGate()
        {
            string key = $"operator-{Guid.NewGuid():N}";

            await using (NodeWebAPIHost nodeWebAPIHost_Off = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(false, key)))
            {
                foreach (HttpMethod httpMethod in new[] { HttpMethod.Get, HttpMethod.Post })
                {
                    using HttpResponseMessage httpResponseMessage = await SendAdminSettingAsync(nodeWebAPIHost_Off, httpMethod, key, AdminSettingBody("jobs.maxPerHour", null, 100, "fact"));
                    Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
                }
            }

            await using (NodeWebAPIHost nodeWebAPIHost_Blank = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, string.Empty)))
            {
                foreach (HttpMethod httpMethod in new[] { HttpMethod.Get, HttpMethod.Post })
                {
                    foreach (string? key_Sent in new string?[] { null, string.Empty, " " })
                    {
                        using HttpResponseMessage httpResponseMessage = await SendAdminSettingAsync(nodeWebAPIHost_Blank, httpMethod, key_Sent, AdminSettingBody("jobs.maxPerHour", null, 100, "fact"));
                        Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
                    }
                }
            }

            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using System.Security.Cryptography.ECDsa eCDsa = NewNodeKey();

            List<(string Name, string? Key, string? Token)> requests =
            [
                ("no header", null, null),
                ("another key", key + "x", null),
                ("the key in upper case", key.ToUpperInvariant(), null),
                ("a fresh user session", null, SessionOf(nodeWebAPIHost, nodeUser)),
                ("a fresh user session and another key", "wrong", SessionOf(nodeWebAPIHost, nodeUser)),
                ("a personal access token", null, nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead)),
                ("a job token", null, "digi_job_" + Guid.NewGuid().ToString("N")),
            ];

            foreach (HttpMethod httpMethod in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                foreach ((string name, string? key_Sent, string? token) in requests)
                {
                    using HttpResponseMessage httpResponseMessage = await SendAdminSettingAsync(nodeWebAPIHost, httpMethod, key_Sent, AdminSettingBody("jobs.maxPerHour", null, 100, "fact"), token);
                    Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized, $"{httpMethod} with {name}: {(int)httpResponseMessage.StatusCode}");
                }
            }

            using HttpResponseMessage httpResponseMessage_Granted = await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Get, key);
            Assert.Equal(nodeWebAPIHost.HasDatabase ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, httpResponseMessage_Granted.StatusCode);

            // A machine session is no key either.
            if (nodeWebAPIHost.HasDatabase)
            {
                await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
                Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
                string sessionToken_Node = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
                using HttpResponseMessage httpResponseMessage_Node = await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Get, null, null, sessionToken_Node);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Node.StatusCode);
            }
        }

        /// <summary>
        /// Proves the list of the operator: the settings a route can change with their default and range, the value for everybody, and with <c>userId</c> the values of that account and its use of the limits; the settings at the machine are not in it; an unknown account answers 404.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminSettingsController_List()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            using System.Security.Cryptography.ECDsa eCDsa = NewNodeKey();
            await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);

            await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxPerHour", null, 100);
            await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxPerHour", nodeUser.UserId, 40);
            await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxPerHour", nodeUser_Other.UserId, 7);

            using HttpResponseMessage httpResponseMessage_All = await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Get, key);
            NodeSettingsResult nodeSettingsResult_All = await ReadAsync<NodeSettingsResult>(httpResponseMessage_All);
            List<NodeSettingResult> nodeSettingResults_All = nodeSettingsResult_All.NodeSettingResults!;
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().Where(x => x.NodeSettingSources!.Count != 0).Select(x => x.Key), nodeSettingResults_All.Select(x => x.Key));
            Assert.DoesNotContain(nodeSettingResults_All, x => x.Key == "MaxCpuPercent");
            Assert.Empty(nodeSettingsResult_All.NodeSettingUsages!);

            NodeSettingResult nodeSettingResult_All = nodeSettingResults_All.First(x => x.Key == "jobs.maxPerHour");
            Assert.Equal((100, 100, NodeSettingSource.Platform, 100, 60, 1, 1000), (nodeSettingResult_All.Value, nodeSettingResult_All.Allowed, nodeSettingResult_All.Source, nodeSettingResult_All.PlatformValue, nodeSettingResult_All.DefaultValue, nodeSettingResult_All.Minimum, nodeSettingResult_All.Maximum));
            Assert.Null(nodeSettingResult_All.AccountValue);

            // What the operator's page shows of a setting comes with it, so the page keeps no list of its own.
            Assert.Equal(("New jobs per account and hour", "jobs"), (nodeSettingResult_All.Description, nodeSettingResult_All.Unit));
            Assert.Contains(NodeSettingSource.Account, nodeSettingResult_All.NodeSettingSources!);
            Assert.All(nodeSettingResults_All, x => Assert.False(string.IsNullOrWhiteSpace(x.Description), x.Key));

            using HttpResponseMessage httpResponseMessage_User = await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Get, key, null, null, nodeUser.UserId);
            NodeSettingsResult nodeSettingsResult_User = await ReadAsync<NodeSettingsResult>(httpResponseMessage_User);
            NodeSettingResult nodeSettingResult_User = nodeSettingsResult_User.NodeSettingResults!.First(x => x.Key == "jobs.maxPerHour");
            Assert.Equal((40, NodeSettingSource.Account, 40, 100), (nodeSettingResult_User.Value, nodeSettingResult_User.Source, nodeSettingResult_User.AccountValue, nodeSettingResult_User.PlatformValue));
            Assert.Equal(1, nodeSettingsResult_User.NodeSettingUsages!.First(x => x.Key == "nodes.maxPerAccount").Value);

            using HttpResponseMessage httpResponseMessage_Unknown = await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Get, key, null, null, nodeUser.UserId + 1_000_000);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotFound, await NodeErrorCodeAsync(httpResponseMessage_Unknown, HttpStatusCode.NotFound));
        }

        /// <summary>
        /// Proves the refusals of <c>POST node/admin/settings</c>: an unknown setting or account answers 404; a setting at a level it does not have, a missing reason (for everybody and for one account), a missing <c>Key</c> or <c>Value</c> and a value that is not a whole number answer 400; a body that is not JSON answers 415 (MVC refuses it before the route).
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminSettingsController_Refusals()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();

            async Task AssertAsync(HttpStatusCode httpStatusCode, string body, string name)
            {
                using HttpResponseMessage httpResponseMessage = await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Post, key, body);
                Assert.True(httpResponseMessage.StatusCode == httpStatusCode, $"{name}: {(int)httpResponseMessage.StatusCode} {await httpResponseMessage.Content.ReadAsStringAsync()}");
            }

            await AssertAsync(HttpStatusCode.NotFound, AdminSettingBody("jobs.unknown", null, 5, "fact"), "an unknown setting");
            await AssertAsync(HttpStatusCode.NotFound, AdminSettingBody("jobs.maxActive", nodeUser.UserId + 1_000_000, 5, "fact"), "an unknown account");
            await AssertAsync(HttpStatusCode.BadRequest, AdminSettingBody("nodes.maxMembers", nodeUser.UserId, 5, "fact"), "a setting for everybody only, set for one account");
            await AssertAsync(HttpStatusCode.BadRequest, AdminSettingBody("notify.longJobMinutes", null, 5, "fact"), "a free choice of the user, set for everybody");
            await AssertAsync(HttpStatusCode.BadRequest, AdminSettingBody("retention.jobDays", nodeUser.UserId, 60, "fact"), "a retention, set for one account");
            await AssertAsync(HttpStatusCode.BadRequest, AdminSettingBody("MaxCpuPercent", null, 50, "fact"), "a setting at the machine");
            await AssertAsync(HttpStatusCode.BadRequest, AdminSettingBody("jobs.maxActive", null, 30, null), "no reason for everybody");
            await AssertAsync(HttpStatusCode.BadRequest, AdminSettingBody("jobs.maxActive", null, 30, "   "), "a blank reason for everybody");
            await AssertAsync(HttpStatusCode.BadRequest, AdminSettingBody("jobs.maxActive", nodeUser.UserId, 30, null), "no reason for one account");
            await AssertAsync(HttpStatusCode.BadRequest, AdminSettingBody("jobs.maxActive", null, 30, new string('x', 501)), "a reason that is too long");
            await AssertAsync(HttpStatusCode.BadRequest, "{\"Key\":\"jobs.maxActive\",\"Reason\":\"fact\"}", "no Value");
            await AssertAsync(HttpStatusCode.BadRequest, "{\"Key\":\"jobs.maxActive\",\"Value\":1.5,\"Reason\":\"fact\"}", "a value that is not whole");
            await AssertAsync(HttpStatusCode.BadRequest, "{\"Key\":\"jobs.maxActive\",\"Value\":\"30\",\"Reason\":\"fact\"}", "a value that is text");
            await AssertAsync(HttpStatusCode.BadRequest, "{\"Value\":30,\"Reason\":\"fact\"}", "no Key");

            using (HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, "node/admin/settings") { Content = new StringContent(AdminSettingBody("jobs.maxActive", null, 30, "fact"), System.Text.Encoding.UTF8, "text/plain") })
            {
                httpRequestMessage.Headers.Add("key", key);
                using HttpResponseMessage httpResponseMessage = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
                Assert.Equal(HttpStatusCode.UnsupportedMediaType, httpResponseMessage.StatusCode);
            }

            // Nothing of it was stored.
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.setting"));
        }

        /// <summary>
        /// Proves that <c>Value: null</c> resets a value at the level it was set, that the answer is the setting as it counts after the change, and that the in-memory values for everybody are renewed at once: the cache the controllers share holds the new value when the route has answered, and a value written behind its back is read only after the renewal time of 60 s or an explicit renewal.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminSettingsController_ResetAndRenewal()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();

            async Task<long> CachedAsync()
            {
                return (await nodeWebAPIHost.SettingCache.NodeSettingResultsAsync(nodeWebAPIHost.Converter))!.First(x => x.Key == "jobs.maxPerHour").Value;
            }

            Assert.Equal(60, await CachedAsync());

            NodeSettingResult nodeSettingResult_Platform = await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxPerHour", null, 100);
            Assert.Equal((100, NodeSettingSource.Platform), (nodeSettingResult_Platform.Value, nodeSettingResult_Platform.Source));
            Assert.Equal(100, await CachedAsync());

            NodeSettingResult nodeSettingResult_Account = await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxPerHour", nodeUser.UserId, 30);
            Assert.Equal((30, NodeSettingSource.Account, 30, 100), (nodeSettingResult_Account.Value, nodeSettingResult_Account.Source, nodeSettingResult_Account.Allowed, nodeSettingResult_Account.PlatformValue));
            Assert.Equal(100, await CachedAsync());

            // Reset at the level of the account: the value for everybody counts again for it.
            NodeSettingResult nodeSettingResult_AccountReset = await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxPerHour", nodeUser.UserId, null);
            Assert.Equal((100, NodeSettingSource.Platform), (nodeSettingResult_AccountReset.Value, nodeSettingResult_AccountReset.Source));
            Assert.Null(nodeSettingResult_AccountReset.AccountValue);
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.setting WHERE user_id = {nodeUser.UserId}"));

            // Reset at the level of everybody: the default counts again, at once.
            NodeSettingResult nodeSettingResult_PlatformReset = await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxPerHour", null, null);
            Assert.Equal((60, NodeSettingSource.Undefined), (nodeSettingResult_PlatformReset.Value, nodeSettingResult_PlatformReset.Source));
            Assert.Equal(60, await CachedAsync());
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.setting"));

            // A value written behind the back of the routes is not seen until the cache is renewed.
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await nodeWebAPIHost.Converter.SetNodeSettingAsync("jobs.maxPerHour", NodeSettingSource.Platform, null, 80, "fact")).Outcome);
            Assert.Equal(60, await CachedAsync());
            Assert.Equal(80, (await nodeWebAPIHost.SettingCache.RenewAsync(nodeWebAPIHost.Converter))!.First(x => x.Key == "jobs.maxPerHour").Value);
            Assert.Equal(80, await CachedAsync());
        }

        /// <summary>
        /// Proves that the in-memory values for everybody are read again after 60 s without a route: the cache keeps what it read until the renewal time has passed on the clock it runs with, then reads the database again, and a value that cannot be read is no value (null), not the default.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSettingCache_RenewsEverySixtySeconds()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            TestTimeProvider testTimeProvider = new(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
            using NodeSettingCache nodeSettingCache = new(testTimeProvider);

            async Task<long> ValueAsync()
            {
                return (await nodeSettingCache.NodeSettingResultsAsync(nodeWebAPIHost.Converter))!.First(x => x.Key == "heartbeat.nextSeconds").Value;
            }

            Assert.Equal(15, await ValueAsync());
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await nodeWebAPIHost.Converter.SetNodeSettingAsync("heartbeat.nextSeconds", NodeSettingSource.Platform, null, 20, "fact")).Outcome);

            testTimeProvider.UtcNow = testTimeProvider.UtcNow.AddSeconds(59);
            Assert.Equal(15, await ValueAsync());

            testTimeProvider.UtcNow = testTimeProvider.UtcNow.AddSeconds(1);
            Assert.Equal(20, await ValueAsync());

            // Without a database nothing is served, and nothing is kept.
            Assert.Null(await nodeSettingCache.RenewAsync(new DiGi.Node.PostgreSQL.Classes.NodePostgreSQLConverter(null)));
            Assert.Null(await nodeSettingCache.NodeSettingResultsAsync(new DiGi.Node.PostgreSQL.Classes.NodePostgreSQLConverter(null)));
            Assert.Null(await nodeSettingCache.NodeSettingResultsAsync(null));
        }

        /// <summary>
        /// Proves that a lowered limit stops and deletes nothing (24 §7 rule 1): an account with two machines for which the operator sets the machine limit to one keeps both, sees them, and its next pairing is refused with 409.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminSettingsController_LoweredMachineLimit_RemovesNothing()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using System.Security.Cryptography.ECDsa eCDsa_1 = NewNodeKey();
            using System.Security.Cryptography.ECDsa eCDsa_2 = NewNodeKey();
            using System.Security.Cryptography.ECDsa eCDsa_3 = NewNodeKey();
            await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa_1);
            await PairMachineAsync(nodeWebAPIHost, nodeUser, "Desktop", eCDsa_2);

            await SetAdminSettingAsync(nodeWebAPIHost, key, "nodes.maxPerAccount", nodeUser.UserId, 1);

            using HttpResponseMessage httpResponseMessage_List = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/nodes", SessionOf(nodeWebAPIHost, nodeUser));
            Assert.Equal(2, (await ReadAsync<NodeOverviewsResult>(httpResponseMessage_List)).NodeOverviews!.Count);

            NodePairingRequest nodePairingRequest = new("Third", null, null, null, PublicKeyOf(eCDsa_3), NodeKeyKind.Software);
            using HttpRequestMessage httpRequestMessage_Start = new(HttpMethod.Post, "node/pairings") { Content = Json(nodePairingRequest) };
            using HttpResponseMessage httpResponseMessage_Start = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_Start);
            NodePairingResult nodePairingResult = await ReadAsync<NodePairingResult>(httpResponseMessage_Start);

            NodePairingApproveRequest nodePairingApproveRequest = new(nodePairingResult.UserCode, null, null);
            using HttpResponseMessage httpResponseMessage_Approve = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/pairings/approve", SessionOf(nodeWebAPIHost, nodeUser), nodePairingApproveRequest);
            Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage_Approve.StatusCode);

            Assert.Equal("2", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.node WHERE revoked_at IS NULL"));
        }

        /// <summary>
        /// Sends a request to <c>node/admin/settings</c> with the operator key in the header <c>key</c> and nothing else unless given.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="httpMethod">The method.</param>
        /// <param name="key">The operator key, or null for no header.</param>
        /// <param name="body">The JSON body of a POST, or null for an empty object.</param>
        /// <param name="token">A <c>Bearer</c> credential to send as well, or null for none.</param>
        /// <param name="userId">The account of a GET, or null for everybody.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> SendAdminSettingAsync(NodeWebAPIHost nodeWebAPIHost, HttpMethod httpMethod, string? key, string? body = null, string? token = null, int? userId = null)
        {
            using HttpRequestMessage httpRequestMessage = new(httpMethod, userId is null ? "node/admin/settings" : $"node/admin/settings?userId={userId}");
            if (httpMethod != HttpMethod.Get)
            {
                httpRequestMessage.Content = new StringContent(body ?? "{}", System.Text.Encoding.UTF8, "application/json");
            }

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
        /// Writes the body of a <c>POST node/admin/settings</c>. A value of null is written as an explicit <c>null</c>, which resets.
        /// </summary>
        /// <param name="key">The key of the setting.</param>
        /// <param name="userId">The account, or null for everybody.</param>
        /// <param name="value">The value, or null to reset.</param>
        /// <param name="reason">The reason, or null for none.</param>
        /// <returns>The JSON text.</returns>
        private static string AdminSettingBody(string? key, int? userId, long? value, string? reason)
        {
            JsonObject jsonObject = new() { ["Key"] = key, ["Value"] = value };
            if (userId is not null)
            {
                jsonObject["UserId"] = userId;
            }

            if (reason is not null)
            {
                jsonObject["Reason"] = reason;
            }

            return jsonObject.ToJsonString();
        }

        /// <summary>
        /// Sets or resets one value through the operator route and expects it to be accepted.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="key">The operator key.</param>
        /// <param name="settingKey">The key of the setting.</param>
        /// <param name="userId">The account, or null for everybody.</param>
        /// <param name="value">The value, or null to reset.</param>
        /// <returns>The setting as it counts after the change.</returns>
        private static async Task<NodeSettingResult> SetAdminSettingAsync(NodeWebAPIHost nodeWebAPIHost, string key, string settingKey, int? userId, long? value)
        {
            using HttpResponseMessage httpResponseMessage = await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Post, key, AdminSettingBody(settingKey, userId, value, "The fact changes a value."));
            return await ReadAsync<NodeSettingResult>(httpResponseMessage);
        }

        /// <summary>
        /// Reads the error code of an answer that must have the given status.
        /// </summary>
        /// <param name="httpResponseMessage">The answer.</param>
        /// <param name="httpStatusCode">The status the answer must have.</param>
        /// <returns>The code of the error, the text of the message with it on a mismatch of the status.</returns>
        private static async Task<string?> NodeErrorCodeAsync(HttpResponseMessage httpResponseMessage, HttpStatusCode httpStatusCode)
        {
            string text = await httpResponseMessage.Content.ReadAsStringAsync();
            Assert.True(httpResponseMessage.StatusCode == httpStatusCode, $"{(int)httpResponseMessage.StatusCode} instead of {(int)httpStatusCode}: {text}");
            return Core.Convert.ToDiGi<NodeErrorResult>(text)?.FirstOrDefault()?.Code;
        }
    }
}
