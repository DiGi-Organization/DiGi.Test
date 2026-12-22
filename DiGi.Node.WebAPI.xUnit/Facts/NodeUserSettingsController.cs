using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves that each end of the range of every setting an operator can set for everybody is accepted and one step beyond it is refused with 400 naming the range (24 §8).
        /// <para>A setting that depends on another (24 §7 rule 3) is tried after its partner has been moved out of the way.</para>
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSettings_Range_Platform()
        {
            await AssertSettingRangeAsync(NodeSettingSource.Platform);
        }

        /// <summary>
        /// Proves that each end of the range of every setting an operator can set for one account is accepted and one step beyond it is refused with 400 naming the range (24 §8).
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSettings_Range_Account()
        {
            await AssertSettingRangeAsync(NodeSettingSource.Account);
        }

        /// <summary>
        /// Proves that each end of the range of every setting a user can set is accepted and one step beyond it is refused with 400 naming the range (24 §8): the own minimum of a user where it differs (14 days of a retention), and for a limit the end is the value that is allowed.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSettings_Range_User()
        {
            await AssertSettingRangeAsync(NodeSettingSource.User);
        }

        /// <summary>
        /// Proves that each pair of settings that depend on each other (24 §7 rule 3) is refused in both orders with 409 naming both settings, for everybody, for one account and for a user: the lower one is not above the upper one however the two get there.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSettings_Pairs_BothOrders()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new DiGi.Node.WebAPI.Classes.NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string session = SessionOf(nodeWebAPIHost, nodeUser);

            async Task AssertAsync(NodeSettingSource nodeSettingSource, string settingKey, long value, HttpStatusCode httpStatusCode, params string[] keys)
            {
                using HttpResponseMessage httpResponseMessage = nodeSettingSource == NodeSettingSource.User
                    ? await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, UserSettingBody(settingKey, value))
                    : await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Post, key, AdminSettingBody(settingKey, nodeSettingSource == NodeSettingSource.Account ? nodeUser.UserId : null, value, "The fact changes a value."));
                string text = await httpResponseMessage.Content.ReadAsStringAsync();
                Assert.True(httpResponseMessage.StatusCode == httpStatusCode, $"{nodeSettingSource} {settingKey} {value}: {(int)httpResponseMessage.StatusCode} {text}");
                foreach (string key_Named in keys)
                {
                    Assert.Contains(key_Named, text);
                }
            }

            string[] keys_Workflows = ["workflows.maxRunning", "jobs.maxActive"];
            string[] keys_Retention = ["retention.outputDays", "retention.jobDays"];

            // The workflows of an account are held to its jobs, for everybody and for one account.
            foreach (NodeSettingSource nodeSettingSource in new[] { NodeSettingSource.Platform, NodeSettingSource.Account })
            {
                await ExecuteAsync(npgsqlConnection, "DELETE FROM node.setting");

                // The jobs first: below the 5 workflows that are allowed.
                await AssertAsync(nodeSettingSource, "jobs.maxActive", 4, HttpStatusCode.Conflict, keys_Workflows);
                await AssertAsync(nodeSettingSource, "jobs.maxActive", 8, HttpStatusCode.OK);

                // The workflows first: above the 8 jobs that are allowed.
                await AssertAsync(nodeSettingSource, "workflows.maxRunning", 9, HttpStatusCode.Conflict, keys_Workflows);
                await AssertAsync(nodeSettingSource, "workflows.maxRunning", 8, HttpStatusCode.OK);
            }

            // The files are not kept longer than the jobs, for everybody.
            await ExecuteAsync(npgsqlConnection, "DELETE FROM node.setting");
            await AssertAsync(NodeSettingSource.Platform, "retention.jobDays", 60, HttpStatusCode.Conflict, keys_Retention);
            await AssertAsync(NodeSettingSource.Platform, "retention.outputDays", 120, HttpStatusCode.Conflict, keys_Retention);
            await AssertAsync(NodeSettingSource.Platform, "retention.outputDays", 60, HttpStatusCode.OK);
            await AssertAsync(NodeSettingSource.Platform, "retention.jobDays", 59, HttpStatusCode.Conflict, keys_Retention);
            await AssertAsync(NodeSettingSource.Platform, "retention.jobDays", 60, HttpStatusCode.OK);

            // And for a user, whose own values are checked against the ones that count after the waiting time.
            await ExecuteAsync(npgsqlConnection, "DELETE FROM node.setting");
            await AssertAsync(NodeSettingSource.User, "retention.jobDays", 60, HttpStatusCode.Conflict, keys_Retention);
            await AssertAsync(NodeSettingSource.User, "retention.outputDays", 40, HttpStatusCode.OK);
            await AssertAsync(NodeSettingSource.User, "retention.jobDays", 60, HttpStatusCode.OK);
            await AssertAsync(NodeSettingSource.User, "retention.outputDays", 70, HttpStatusCode.Conflict, keys_Retention);
            await AssertAsync(NodeSettingSource.User, "retention.jobDays", 39, HttpStatusCode.Conflict, keys_Retention);
        }

        /// <summary>
        /// Proves what a user cannot do on <c>POST node/user/settings</c>: change a setting only the operator sets (403), a setting at the machine (403), another account's value (403, however it is named in the body), a looser limit than the one allowed (403), and what the route does with other bodies: an unknown setting answers 404, a value beyond the range 400 (not 403), a body without <c>Value</c> 400 and one that is not JSON 415 (MVC refuses it before the route). Nothing of it changes a value, and the values of another account stay as they are.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserSettingsController_Refusals()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new DiGi.Node.WebAPI.Classes.NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string session = SessionOf(nodeWebAPIHost, nodeUser);

            await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxPerHour", nodeUser_Other.UserId, 7);
            const string rowsQuery = "SELECT string_agg(key || ':' || source || ':' || coalesce(user_id::text, '') || ':' || coalesce(value::text, ''), ',' ORDER BY key, source, user_id) FROM node.setting";
            string rows_Before = (await ScalarAsync(npgsqlConnection, rowsQuery))!;

            async Task AssertAsync(HttpStatusCode httpStatusCode, string body, string name)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, body);
                string text = await httpResponseMessage.Content.ReadAsStringAsync();
                Assert.True(httpResponseMessage.StatusCode == httpStatusCode, $"{name}: {(int)httpResponseMessage.StatusCode} {text}");
            }

            await AssertAsync(HttpStatusCode.Forbidden, UserSettingBody("jobs.maxActive", 5), "a limit only the operator sets");
            await AssertAsync(HttpStatusCode.Forbidden, UserSettingBody("nodes.maxMembers", 5), "a setting for everybody only");
            await AssertAsync(HttpStatusCode.Forbidden, UserSettingBody("MaxCpuPercent", 50), "a setting at the machine");
            await AssertAsync(HttpStatusCode.Forbidden, UserSettingBody("jobs.maxPerHour", 5, nodeUser_Other.UserId), "another account's value, named by its id");
            await AssertAsync(HttpStatusCode.Forbidden, UserSettingBody("notify.longJobMinutes", 45, nodeUser_Other.UserId), "another account's value of a setting the user may set");
            await AssertAsync(HttpStatusCode.Forbidden, "{\"Key\":\"notify.longJobMinutes\",\"Value\":45,\"userid\":1}", "another account's value, named in lower case");
            await AssertAsync(HttpStatusCode.Forbidden, $"{{\"Key\":\"notify.longJobMinutes\",\"Value\":45,\"Email\":\"{nodeUser_Other.Email}\"}}", "another account's value, named by its e-mail");
            await AssertAsync(HttpStatusCode.Forbidden, UserSettingBody("retention.jobDays", 91), "a looser limit than the 90 days that are allowed");
            await AssertAsync(HttpStatusCode.Forbidden, UserSettingBody("retention.jobDays", 365), "the largest value of the range, above the allowed one");
            await AssertAsync(HttpStatusCode.NotFound, UserSettingBody("jobs.unknown", 5), "an unknown setting");
            await AssertAsync(HttpStatusCode.BadRequest, UserSettingBody("retention.jobDays", 366), "a value beyond the range is no looser limit");
            await AssertAsync(HttpStatusCode.BadRequest, UserSettingBody("retention.jobDays", 13), "a value below the own minimum of a user");
            await AssertAsync(HttpStatusCode.BadRequest, UserSettingBody("notify.longJobMinutes", 4), "a free choice below its range");
            await AssertAsync(HttpStatusCode.BadRequest, "{\"Key\":\"notify.longJobMinutes\"}", "no Value");
            await AssertAsync(HttpStatusCode.BadRequest, "{\"Key\":\"notify.longJobMinutes\",\"Value\":4.5}", "a value that is not whole");
            await AssertAsync(HttpStatusCode.BadRequest, "{\"Value\":45}", "no Key");

            using (HttpResponseMessage httpResponseMessage = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, UserSettingBody("notify.longJobMinutes", 45), null, "text/plain"))
            {
                Assert.Equal(HttpStatusCode.UnsupportedMediaType, httpResponseMessage.StatusCode);
            }

            Assert.Equal(rows_Before, await ScalarAsync(npgsqlConnection, rowsQuery));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.SettingChanged} AND recipient_user_id = {nodeUser.UserId}"));
        }

        /// <summary>
        /// Proves who is turned away from both routes of <c>node/user/settings</c>: no credential, a machine session and a job token (401), a personal access token of every scope (401, a read token included, because the settings are closed to tokens), the assistant by its header on both routes (403 <c>NotForModels</c>, also with a session that is not fresh, whatever the case of the header), an unknown subject (400), and on the <c>POST</c> a session that is not fresh (403 <c>SessionNotFresh</c>) while the <c>GET</c> accepts it.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserSettingsController_Credentials()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using System.Security.Cryptography.ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken_Node = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            string session = SessionOf(nodeWebAPIHost, nodeUser);
            string session_NotFresh = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email)!;
            string body = UserSettingBody("notify.longJobMinutes", 45);

            List<string> scopes = [.. typeof(DiGi.WebAPI.Constants.AccessTokenScope).GetFields(BindingFlags.Public | BindingFlags.Static).Where(x => x.IsLiteral).Select(x => (string)x.GetRawConstantValue()!)];
            Assert.Contains(DiGi.WebAPI.Constants.AccessTokenScope.NodeRead, scopes);

            List<(string Name, string? Token)> credentials =
            [
                .. scopes.Select(x => ($"token {x}", (string?)nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, x))),
                ("no credential", null),
                ("machine session", sessionToken_Node),
                ("job token", "digi_job_" + Guid.NewGuid().ToString("N")),
            ];

            foreach (HttpMethod httpMethod in new[] { HttpMethod.Get, HttpMethod.Post })
            {
                foreach ((string name, string? token) in credentials)
                {
                    using HttpResponseMessage httpResponseMessage = await SendUserSettingAsync(nodeWebAPIHost, httpMethod, token, body);
                    Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized, $"{httpMethod} with {name}: {(int)httpResponseMessage.StatusCode}");

                    // A model with a token is no better off.
                    using HttpResponseMessage httpResponseMessage_Assistant = await SendUserSettingAsync(nodeWebAPIHost, httpMethod, token, body, DiGi.Node.Constants.HeaderName.SubjectAssistant);
                    Assert.True(httpResponseMessage_Assistant.StatusCode == HttpStatusCode.Unauthorized, $"{httpMethod} as the assistant with {name}: {(int)httpResponseMessage_Assistant.StatusCode}");
                }

                foreach (string subject in new[] { DiGi.Node.Constants.HeaderName.SubjectAssistant, "assistant", " Assistant " })
                {
                    foreach (string session_Subject in new[] { session, session_NotFresh })
                    {
                        using HttpResponseMessage httpResponseMessage = await SendUserSettingAsync(nodeWebAPIHost, httpMethod, session_Subject, body, subject);
                        Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotForModels, await NodeErrorCodeAsync(httpResponseMessage, HttpStatusCode.Forbidden));
                    }
                }

                using HttpResponseMessage httpResponseMessage_Unknown = await SendUserSettingAsync(nodeWebAPIHost, httpMethod, session, body, "Robot");
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_Unknown.StatusCode);
            }

            // The assistant's request changed nothing, and a session that is not fresh may read but not change.
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.setting"));

            using HttpResponseMessage httpResponseMessage_Read = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Get, session_NotFresh, null);
            Assert.NotEmpty((await ReadAsync<NodeSettingsResult>(httpResponseMessage_Read)).NodeSettingResults!);

            using HttpResponseMessage httpResponseMessage_NotFresh = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session_NotFresh, body);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.SessionNotFresh, await NodeErrorCodeAsync(httpResponseMessage_NotFresh, HttpStatusCode.Forbidden));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.setting"));

            using HttpResponseMessage httpResponseMessage_Fresh = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, body);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Fresh.StatusCode);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.setting"));
        }

        /// <summary>
        /// Proves what the user sees and does on <c>node/user/settings</c>: <c>GET</c> gives the settings with the effective value, the allowed one, the value of each level and the range - none of another account's - and the use of the limits; <c>POST</c> sets a free choice at once, resets it with <c>Value: null</c>, lets a shorter retention wait, lets the user take it back, and tells the account with a Notice for each change that changes something.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserSettingsController_ReadAndChange()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new DiGi.Node.WebAPI.Classes.NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string session = SessionOf(nodeWebAPIHost, nodeUser);
            using System.Security.Cryptography.ECDsa eCDsa = NewNodeKey();
            await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);

            await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxActive", null, 30);
            await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxActive", nodeUser.UserId, 25);
            await SetAdminSettingAsync(nodeWebAPIHost, key, "jobs.maxActive", nodeUser_Other.UserId, 17);

            using HttpResponseMessage httpResponseMessage_Get = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Get, session, null);
            string text = await httpResponseMessage_Get.Content.ReadAsStringAsync();
            NodeSettingsResult nodeSettingsResult = await ReadAsync<NodeSettingsResult>(httpResponseMessage_Get);
            Assert.DoesNotContain(nodeUser_Other.Email!, text);
            Assert.DoesNotContain(nodeSettingsResult.NodeSettingResults!, x => DiGi.Node.Query.NodeSettingDefinition(x.Key)!.NodeSettingSources!.Count == 0);
            Assert.Equal(DiGi.Node.Create.NodeSettingDefinitions().Where(x => x.NodeSettingSources!.Count != 0).Select(x => x.Key), nodeSettingsResult.NodeSettingResults!.Select(x => x.Key));

            NodeSettingResult nodeSettingResult_Jobs = nodeSettingsResult.NodeSettingResults!.First(x => x.Key == "jobs.maxActive");
            Assert.Equal((25L, 25L, NodeSettingSource.Account, 30L, 25L, 20L, 1L, 200L), (nodeSettingResult_Jobs.Value, nodeSettingResult_Jobs.Allowed, nodeSettingResult_Jobs.Source, nodeSettingResult_Jobs.PlatformValue, nodeSettingResult_Jobs.AccountValue, nodeSettingResult_Jobs.DefaultValue, nodeSettingResult_Jobs.Minimum, nodeSettingResult_Jobs.Maximum));
            Assert.Null(nodeSettingResult_Jobs.UserValue);
            Assert.Null(nodeSettingResult_Jobs.UserMinimum);
            NodeSettingResult nodeSettingResult_Retention = nodeSettingsResult.NodeSettingResults!.First(x => x.Key == "retention.jobDays");
            Assert.Equal((30L, (long?)14L), (nodeSettingResult_Retention.Minimum, nodeSettingResult_Retention.UserMinimum));
            Assert.Equal(["nodes.maxPerAccount=1", "jobs.maxActive=0", "jobs.maxPerHour=0"], nodeSettingsResult.NodeSettingUsages!.Select(x => $"{x.Key}={x.Value}"));

            // A free choice counts at once, as the user's own value.
            using HttpResponseMessage httpResponseMessage_Set = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, UserSettingBody("notify.longJobMinutes", 45));
            NodeSettingResult nodeSettingResult_Set = await ReadAsync<NodeSettingResult>(httpResponseMessage_Set);
            Assert.Equal((45L, NodeSettingSource.User, 45L, 30L), (nodeSettingResult_Set.Value, nodeSettingResult_Set.Source, nodeSettingResult_Set.UserValue, nodeSettingResult_Set.DefaultValue));

            using HttpResponseMessage httpResponseMessage_Reset = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, UserSettingBody("notify.longJobMinutes", null));
            NodeSettingResult nodeSettingResult_Reset = await ReadAsync<NodeSettingResult>(httpResponseMessage_Reset);
            Assert.Equal((30L, NodeSettingSource.Undefined), (nodeSettingResult_Reset.Value, nodeSettingResult_Reset.Source));
            Assert.Null(nodeSettingResult_Reset.UserValue);
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.setting WHERE user_id = {nodeUser.UserId} AND key = 'notify.longJobMinutes'"));

            // A shorter retention waits seven days: the old period counts until then.
            using HttpResponseMessage httpResponseMessage_Shorter = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, UserSettingBody("retention.outputDays", 60));
            NodeSettingResult nodeSettingResult_Shorter = await ReadAsync<NodeSettingResult>(httpResponseMessage_Shorter);
            Assert.Equal(90, nodeSettingResult_Shorter.Value);
            Assert.Equal("60", await ScalarAsync(npgsqlConnection, $"SELECT value FROM node.setting WHERE user_id = {nodeUser.UserId} AND key = 'retention.outputDays'"));
            Assert.Equal("true", await ScalarAsync(npgsqlConnection, $"SELECT (effective_at > now() + interval '6 days')::text FROM node.setting WHERE user_id = {nodeUser.UserId} AND key = 'retention.outputDays'"));

            // The user takes it back before it starts: the allowed period counts, at once and stored.
            using HttpResponseMessage httpResponseMessage_Back = await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, UserSettingBody("retention.outputDays", 90));
            Assert.Equal(90, (await ReadAsync<NodeSettingResult>(httpResponseMessage_Back)).Value);
            Assert.Equal("90", await ScalarAsync(npgsqlConnection, $"SELECT value FROM node.setting WHERE user_id = {nodeUser.UserId} AND key = 'retention.outputDays'"));
            Assert.Equal("true", await ScalarAsync(npgsqlConnection, $"SELECT (effective_at <= now())::text FROM node.setting WHERE user_id = {nodeUser.UserId} AND key = 'retention.outputDays'"));

            // The account was told of each change that changed something, and nobody else was.
            Assert.Equal("2", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.SettingChanged} AND recipient_user_id = {nodeUser.UserId} AND severity = {(int)NodeEventSeverity.Notice} AND actor = {(int)NodeEventActor.User}"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.RetentionShortened} AND recipient_user_id = {nodeUser.UserId} AND severity = {(int)NodeEventSeverity.Notice}"));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser_Other.UserId} AND type IN ({(int)NodeEventType.SettingChanged}, {(int)NodeEventType.RetentionShortened}) AND actor = {(int)NodeEventActor.User}"));
        }

        /// <summary>
        /// Sends a request to <c>node/user/settings</c> with a <c>Bearer</c> credential and nothing else unless given; a <c>POST</c> carries the body.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="httpMethod">The method.</param>
        /// <param name="token">The credential, or null for none.</param>
        /// <param name="body">The JSON body of a POST.</param>
        /// <param name="subject">The value of the subject header, or null for no header.</param>
        /// <param name="mediaType">The media type of the body.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> SendUserSettingAsync(NodeWebAPIHost nodeWebAPIHost, HttpMethod httpMethod, string? token, string? body, string? subject = null, string mediaType = "application/json")
        {
            using HttpRequestMessage httpRequestMessage = new(httpMethod, "node/user/settings");
            if (httpMethod != HttpMethod.Get)
            {
                httpRequestMessage.Content = new StringContent(body ?? "{}", System.Text.Encoding.UTF8, mediaType);
            }

            if (token is not null)
            {
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
            }

            if (subject is not null)
            {
                httpRequestMessage.Headers.TryAddWithoutValidation(DiGi.Node.Constants.HeaderName.Subject, subject);
            }

            return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
        }

        /// <summary>
        /// Writes the body of a <c>POST node/user/settings</c>. A value of null is written as an explicit <c>null</c>, which resets.
        /// </summary>
        /// <param name="key">The key of the setting.</param>
        /// <param name="value">The value, or null to reset.</param>
        /// <param name="userId">An account to name in the body, which the route must refuse, or null for none.</param>
        /// <returns>The JSON text.</returns>
        private static string UserSettingBody(string key, long? value, int? userId = null)
        {
            JsonObject jsonObject = new() { ["Key"] = key, ["Value"] = value };
            if (userId is not null)
            {
                jsonObject["UserId"] = userId;
            }

            return jsonObject.ToJsonString();
        }

        /// <summary>
        /// Walks the settings a level can store: for each, below the minimum and above the maximum are refused with 400 naming the range, then the minimum and the maximum are accepted.
        /// </summary>
        /// <param name="nodeSettingSource">The level: everybody and one account through the operator route, the user through the user route.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private static async Task AssertSettingRangeAsync(NodeSettingSource nodeSettingSource)
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new DiGi.Node.WebAPI.Classes.NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string session = SessionOf(nodeWebAPIHost, nodeUser);

            async Task<HttpResponseMessage> SetAsync(NodeSettingSource nodeSettingSource_Set, string settingKey, long value)
            {
                return nodeSettingSource_Set == NodeSettingSource.User
                    ? await SendUserSettingAsync(nodeWebAPIHost, HttpMethod.Post, session, UserSettingBody(settingKey, value))
                    : await SendAdminSettingAsync(nodeWebAPIHost, HttpMethod.Post, key, AdminSettingBody(settingKey, nodeSettingSource_Set == NodeSettingSource.Account ? nodeUser.UserId : null, value, "The fact changes a value."));
            }

            // What has to be in place before the ends of a setting that depends on another can be tried.
            (string Key, NodeSettingSource Source, long Value)[] Partners(string settingKey)
            {
                return (nodeSettingSource, settingKey) switch
                {
                    (NodeSettingSource.Platform, "retention.jobDays") => [("retention.outputDays", NodeSettingSource.Platform, 14)],
                    (NodeSettingSource.Platform, "retention.outputDays") => [("retention.jobDays", NodeSettingSource.Platform, 365)],
                    (NodeSettingSource.Platform, "jobs.maxActive") => [("workflows.maxRunning", NodeSettingSource.Platform, 1)],
                    (NodeSettingSource.Account, "jobs.maxActive") => [("workflows.maxRunning", NodeSettingSource.Account, 1)],
                    (NodeSettingSource.User, "retention.jobDays") => [("retention.jobDays", NodeSettingSource.Platform, 365), ("retention.outputDays", NodeSettingSource.User, 14)],
                    (NodeSettingSource.User, "retention.outputDays") => [("retention.jobDays", NodeSettingSource.Platform, 365), ("retention.outputDays", NodeSettingSource.Platform, 365)],
                    _ => [],
                };
            }

            List<NodeSettingDefinition> nodeSettingDefinitions = [.. DiGi.Node.Create.NodeSettingDefinitions().Where(x => x.NodeSettingSources!.Contains(nodeSettingSource))];
            Assert.NotEmpty(nodeSettingDefinitions);

            List<string> mismatches = [];
            foreach (NodeSettingDefinition nodeSettingDefinition in nodeSettingDefinitions)
            {
                await ExecuteAsync(npgsqlConnection, "DELETE FROM node.setting");

                foreach ((string key_Partner, NodeSettingSource nodeSettingSource_Partner, long value_Partner) in Partners(nodeSettingDefinition.Key!))
                {
                    using HttpResponseMessage httpResponseMessage_Partner = await SetAsync(nodeSettingSource_Partner, key_Partner, value_Partner);
                    if (httpResponseMessage_Partner.StatusCode != HttpStatusCode.OK)
                    {
                        mismatches.Add($"{nodeSettingDefinition.Key}: the partner {key_Partner} could not be set to {value_Partner}: {(int)httpResponseMessage_Partner.StatusCode}");
                    }
                }

                long minimum = nodeSettingSource == NodeSettingSource.User ? nodeSettingDefinition.UserMinimum ?? nodeSettingDefinition.Minimum : nodeSettingDefinition.Minimum;
                long maximum = nodeSettingDefinition.Maximum;

                foreach ((long value, bool accepted) in new[] { (minimum - 1, false), (maximum + 1, false), (minimum, true), (maximum, true) })
                {
                    using HttpResponseMessage httpResponseMessage = await SetAsync(nodeSettingSource, nodeSettingDefinition.Key!, value);
                    string text = await httpResponseMessage.Content.ReadAsStringAsync();
                    HttpStatusCode httpStatusCode = accepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest;
                    if (httpResponseMessage.StatusCode != httpStatusCode)
                    {
                        mismatches.Add($"{nodeSettingSource} {nodeSettingDefinition.Key} {value}: {(int)httpResponseMessage.StatusCode} instead of {(int)httpStatusCode}: {text}");
                    }
                    else if (!accepted && !text.Contains($"between {minimum} and {maximum}", StringComparison.Ordinal))
                    {
                        mismatches.Add($"{nodeSettingSource} {nodeSettingDefinition.Key} {value}: the refusal does not name the range {minimum} to {maximum}: {text}");
                    }
                    else if (accepted && !nodeSettingDefinition.Key!.StartsWith("retention.", StringComparison.Ordinal) && Core.Convert.ToDiGi<NodeSettingResult>(text)?[0].Value != value)
                    {
                        mismatches.Add($"{nodeSettingSource} {nodeSettingDefinition.Key} {value}: the answer does not hold the value: {text}");
                    }
                }
            }

            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        }
    }
}
