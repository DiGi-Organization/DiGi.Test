using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves the page size of <c>GET node/user/events</c> (04 §6): without <c>take</c> 50 events are answered, a larger one is held to 200 and a smaller one to 1.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserEventsController_TakeIsClamped()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.event (id, recipient_user_id, recipient_email, type, severity, actor, created_at) SELECT gen_random_uuid(), {nodeUser.UserId}, '{nodeUser.Email}', {(int)NodeEventType.NodePaired}, {(int)NodeEventSeverity.Info}, {(int)NodeEventActor.System}, now() - make_interval(secs => i) FROM generate_series(1, 201) i");

            async Task<int> CountAsync(string query)
            {
                using HttpResponseMessage httpResponseMessage = await GetEventsAsync(nodeWebAPIHost, "node/user/events" + query, token);
                return (await ReadAsync<NodeEventsResult>(httpResponseMessage)).NodeEvents!.Count;
            }

            Assert.Equal((50, 200, 200, 1), (await CountAsync(string.Empty), await CountAsync("?take=200"), await CountAsync("?take=1000"), await CountAsync("?take=0")));
        }

        // An event written as a row, so a fact chooses its recipient, severity and place in time; second 0 is a minute ago, a higher second is later.
        private static async Task<Guid> InsertEventRouteRowAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, NodeEventType nodeEventType, NodeEventSeverity nodeEventSeverity, int second, Guid? nodeId = null, Guid? jobId = null, string? dataJson = null)
        {
            Guid result = Guid.NewGuid();

            string value_NodeId = nodeId is null ? "NULL" : $"'{nodeId}'";
            string value_JobId = jobId is null ? "NULL" : $"'{jobId}'";
            string value_Data = dataJson is null ? "NULL" : $"'{dataJson}'::jsonb";

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.event (id, recipient_user_id, recipient_email, type, severity, actor, node_id, job_id, data, created_at) VALUES ('{result}', {nodeUser.UserId}, '{nodeUser.Email}', {(int)nodeEventType}, {(int)nodeEventSeverity}, {(int)NodeEventActor.System}, {value_NodeId}, {value_JobId}, {value_Data}, now() - interval '1 minute' + interval '{second} seconds');");

            return result;
        }

        private static async Task<HttpResponseMessage> GetEventsAsync(NodeWebAPIHost nodeWebAPIHost, string route, string? token, string? subject = null)
        {
            return await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, route, token, null, subject);
        }

        private static async Task<HttpResponseMessage> PostRawAsync(NodeWebAPIHost nodeWebAPIHost, string route, string? token, string body, string mediaType = "application/json")
        {
            using HttpRequestMessage httpRequestMessage = new(HttpMethod.Post, route) { Content = new StringContent(body, System.Text.Encoding.UTF8, mediaType) };
            if (token is not null)
            {
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
            }

            return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
        }

        /// <summary>
        /// Proves <c>GET node/user/events</c> (04 §6, 17 §7.3): the session reads the account's own events newest first with a cursor, <c>after</c>, <c>take</c> and <c>before</c> work, a personal access token of scope node.read reads the same feed without any event of severity Security while the same request with the session returns it, other scopes and no credential answer 401, and <c>X-DiGi-Subject: Assistant</c> changes nothing.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserEventsController_Feed()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token_Session = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Read = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);

            Guid nodeId = Guid.NewGuid();
            Guid jobId = Guid.NewGuid();
            Guid id_Started = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.JobStarted, NodeEventSeverity.Info, 1, nodeId, jobId, "{\"packageName\":\"Solar radiation\"}");
            Guid id_Failed = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.JobFailed, NodeEventSeverity.Warning, 2, nodeId, jobId, "{\"packageName\":\"Solar radiation\"}");
            Guid id_Paired = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.NodePaired, NodeEventSeverity.Security, 3, nodeId, null, "{\"machineName\":\"Studio PC\"}");
            Guid id_Offline = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.NodeOffline, NodeEventSeverity.Notice, 4, nodeId, null, "{\"machineName\":\"Studio PC\"}");
            Guid id_Other = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser_Other, NodeEventType.JobFailed, NodeEventSeverity.Warning, 5);

            // The session: every event of the account, newest first, none of another account.
            using HttpResponseMessage httpResponseMessage = await GetEventsAsync(nodeWebAPIHost, "node/user/events", token_Session);
            NodeEventsResult nodeEventsResult = await ReadAsync<NodeEventsResult>(httpResponseMessage);
            Assert.Equal([id_Offline, id_Paired, id_Failed, id_Started], nodeEventsResult.NodeEvents!.Select(x => x.Id));
            Assert.Equal("Job 'Solar radiation' failed. The log tells more.", nodeEventsResult.NodeEvents![2].Text);
            Assert.NotNull(nodeEventsResult.Cursor);
            Assert.True(long.Parse(nodeEventsResult.Cursor!, CultureInfo.InvariantCulture) > 0);

            // A token of node.read reads the same feed, and never a Security event; the same request with the session returns it.
            using HttpResponseMessage httpResponseMessage_Token = await GetEventsAsync(nodeWebAPIHost, "node/user/events", token_Read);
            NodeEventsResult nodeEventsResult_Token = await ReadAsync<NodeEventsResult>(httpResponseMessage_Token);
            Assert.Equal([id_Offline, id_Failed, id_Started], nodeEventsResult_Token.NodeEvents!.Select(x => x.Id));
            Assert.DoesNotContain(id_Paired, nodeEventsResult_Token.NodeEvents!.Select(x => x.Id));
            using HttpResponseMessage httpResponseMessage_Token_Security = await GetEventsAsync(nodeWebAPIHost, "node/user/events?category=Security", token_Read);
            Assert.Empty((await ReadAsync<NodeEventsResult>(httpResponseMessage_Token_Security)).NodeEvents ?? []);
            using HttpResponseMessage httpResponseMessage_Session_Security = await GetEventsAsync(nodeWebAPIHost, "node/user/events?category=Security", token_Session);
            Assert.Equal([id_Paired], (await ReadAsync<NodeEventsResult>(httpResponseMessage_Session_Security)).NodeEvents!.Select(x => x.Id));

            // after and take; the category by name or by number.
            using HttpResponseMessage httpResponseMessage_Take = await GetEventsAsync(nodeWebAPIHost, "node/user/events?take=2", token_Session);
            NodeEventsResult nodeEventsResult_Take = await ReadAsync<NodeEventsResult>(httpResponseMessage_Take);
            Assert.Equal([id_Offline, id_Paired], nodeEventsResult_Take.NodeEvents!.Select(x => x.Id));
            Assert.Null(nodeEventsResult.OlderCursor);
            Assert.NotNull(nodeEventsResult_Take.OlderCursor);
            using HttpResponseMessage httpResponseMessage_Older = await GetEventsAsync(nodeWebAPIHost, $"node/user/events?take=2&before={nodeEventsResult_Take.OlderCursor}", token_Session);
            NodeEventsResult nodeEventsResult_Older = await ReadAsync<NodeEventsResult>(httpResponseMessage_Older);
            Assert.Equal([id_Failed, id_Started], nodeEventsResult_Older.NodeEvents!.Select(x => x.Id));
            Assert.Null(nodeEventsResult_Older.OlderCursor);

            // A token pages back over the events it may see.
            using HttpResponseMessage httpResponseMessage_Token_Older = await GetEventsAsync(nodeWebAPIHost, $"node/user/events?before={nodeEventsResult_Take.OlderCursor}", token_Read);
            Assert.Equal([id_Failed, id_Started], (await ReadAsync<NodeEventsResult>(httpResponseMessage_Token_Older)).NodeEvents!.Select(x => x.Id));
            string? serial_Failed = await ScalarAsync(npgsqlConnection, $"SELECT (extract(epoch FROM created_at) * 1000000)::bigint FROM node.event WHERE id = '{id_Failed}'");
            using HttpResponseMessage httpResponseMessage_After = await GetEventsAsync(nodeWebAPIHost, $"node/user/events?after={serial_Failed}", token_Session);
            Assert.Equal([id_Offline, id_Paired], (await ReadAsync<NodeEventsResult>(httpResponseMessage_After)).NodeEvents!.Select(x => x.Id));
            using HttpResponseMessage httpResponseMessage_Category = await GetEventsAsync(nodeWebAPIHost, $"node/user/events?category={(int)NodeEventCategory.Jobs}", token_Session);
            Assert.Equal([id_Failed], (await ReadAsync<NodeEventsResult>(httpResponseMessage_Category)).NodeEvents!.Select(x => x.Id));
            using HttpResponseMessage httpResponseMessage_Filter = await GetEventsAsync(nodeWebAPIHost, $"node/user/events?nodeId={nodeId}&jobId={jobId}&category=jobs", token_Session);
            Assert.Equal([id_Failed], (await ReadAsync<NodeEventsResult>(httpResponseMessage_Filter)).NodeEvents!.Select(x => x.Id));

            // A take over the limit is clamped, not refused.
            using HttpResponseMessage httpResponseMessage_Clamp = await GetEventsAsync(nodeWebAPIHost, "node/user/events?take=100000", token_Session);
            Assert.Equal(4, (await ReadAsync<NodeEventsResult>(httpResponseMessage_Clamp)).NodeEvents!.Count);

            // The Assistant header changes nothing: the session still reads its feed.
            using HttpResponseMessage httpResponseMessage_Assistant = await GetEventsAsync(nodeWebAPIHost, "node/user/events", token_Session, DiGi.Node.Constants.HeaderName.SubjectAssistant);
            Assert.Equal(4, (await ReadAsync<NodeEventsResult>(httpResponseMessage_Assistant)).NodeEvents!.Count);

            // Another account's feed holds only its own.
            using HttpResponseMessage httpResponseMessage_Other = await GetEventsAsync(nodeWebAPIHost, "node/user/events", SessionOf(nodeWebAPIHost, nodeUser_Other));
            Assert.Equal([id_Other], (await ReadAsync<NodeEventsResult>(httpResponseMessage_Other)).NodeEvents!.Select(x => x.Id));

            // Credentials that are not for this route.
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId_Paired = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string token_Node = await SessionTokenAsync(nodeWebAPIHost, nodeId_Paired, eCDsa);
            foreach (string? token in new string?[] { null, token_Node, "digi_job_" + Guid.NewGuid().ToString("N"), nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead) })
            {
                using HttpResponseMessage httpResponseMessage_Refused = await GetEventsAsync(nodeWebAPIHost, "node/user/events", token);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Refused.StatusCode);
            }
        }

        /// <summary>
        /// Proves the refusals of <c>GET node/user/events</c>: 400 for a negative <c>after</c>, a <c>before</c> that is no cursor, an unknown or undefined category and a malformed id, 404 for a machine or a job the account does not know (and 200 for one it does, a machine that is gone included).
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserEventsController_Filters_Refusals()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token_Session = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Read = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);

            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId_Own = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Own", eCDsa);
            using ECDsa eCDsa_Other = NewNodeKey();
            Guid nodeId_Other = await PairMachineAsync(nodeWebAPIHost, nodeUser_Other, "Other", eCDsa_Other);
            Guid nodeId_Gone = Guid.NewGuid();
            Guid jobId_Gone = Guid.NewGuid();
            Guid jobId_Other = Guid.NewGuid();
            await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.NodeRemoved, NodeEventSeverity.Security, 1, nodeId_Gone, jobId_Gone);
            await InsertEventRouteRowAsync(npgsqlConnection, nodeUser_Other, NodeEventType.JobFailed, NodeEventSeverity.Warning, 2, nodeId_Other, jobId_Other);

            foreach (string token in new[] { token_Session, token_Read })
            {
                foreach (string route in new[] { "node/user/events?after=-1", "node/user/events?category=Nonsense", "node/user/events?category=0", "node/user/events?category=Undefined", "node/user/events?category=99", "node/user/events?nodeId=abc", "node/user/events?jobId=abc", "node/user/events?after=abc", "node/user/events?before=abc", "node/user/events?before=1766398215000000" })
                {
                    using HttpResponseMessage httpResponseMessage = await GetEventsAsync(nodeWebAPIHost, route, token);
                    Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.BadRequest, $"{route} with {(token == token_Session ? "the session" : "the token")}: {(int)httpResponseMessage.StatusCode}");
                }

                foreach (string route in new[] { $"node/user/events?nodeId={nodeId_Other}", $"node/user/events?jobId={jobId_Other}", $"node/user/events?nodeId={Guid.NewGuid()}", $"node/user/events?jobId={Guid.NewGuid()}" })
                {
                    using HttpResponseMessage httpResponseMessage = await GetEventsAsync(nodeWebAPIHost, route, token);
                    Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
                    Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotFound, (await ReadAsync<NodeErrorResult>(httpResponseMessage, HttpStatusCode.NotFound)).Code);
                }
            }

            // The machine of the account, and one that was removed but of which the account was told.
            using HttpResponseMessage httpResponseMessage_Own = await GetEventsAsync(nodeWebAPIHost, $"node/user/events?nodeId={nodeId_Own}", token_Session);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Own.StatusCode);
            using HttpResponseMessage httpResponseMessage_Gone = await GetEventsAsync(nodeWebAPIHost, $"node/user/events?nodeId={nodeId_Gone}&jobId={jobId_Gone}", token_Session);
            Assert.Single((await ReadAsync<NodeEventsResult>(httpResponseMessage_Gone)).NodeEvents!);
        }

        /// <summary>
        /// Proves <c>GET node/user/events/summary</c> and <c>POST node/user/events/read</c> (04 §6): the summary counts the unread events that matter and pins the bell for a decision or a Security event, the session alone may call both (a token of node.read answers 401), reading by ids marks only the account's own events, reading up to a time marks the earlier ones, a body with neither or both answers 400, and the answer of a read is the new summary.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserEventsController_SummaryAndRead()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token_Session = SessionOf(nodeWebAPIHost, nodeUser);

            // A fresh account has nothing to show.
            using HttpResponseMessage httpResponseMessage_Empty = await GetEventsAsync(nodeWebAPIHost, "node/user/events/summary", token_Session);
            NodeEventSummaryResult nodeEventSummaryResult = await ReadAsync<NodeEventSummaryResult>(httpResponseMessage_Empty);
            Assert.Equal((0, false, false), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            Guid id_Warning = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.JobFailed, NodeEventSeverity.Warning, 1);
            Guid id_Info = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.JobStarted, NodeEventSeverity.Info, 2);
            Guid id_Security = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.NodePaired, NodeEventSeverity.Security, 3);
            Guid id_Other = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser_Other, NodeEventType.JobFailed, NodeEventSeverity.Warning, 4);

            using HttpResponseMessage httpResponseMessage_Summary = await GetEventsAsync(nodeWebAPIHost, "node/user/events/summary", token_Session);
            nodeEventSummaryResult = await ReadAsync<NodeEventSummaryResult>(httpResponseMessage_Summary);
            Assert.Equal((2, true, true), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            // Only the session: a token of node.read, a machine and no credential are refused, on both routes.
            string token_Read = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead);
            foreach (string? token in new string?[] { null, token_Read })
            {
                using HttpResponseMessage httpResponseMessage_Refused = await GetEventsAsync(nodeWebAPIHost, "node/user/events/summary", token);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Refused.StatusCode);
                using HttpResponseMessage httpResponseMessage_Refused_Read = await PostRawAsync(nodeWebAPIHost, "node/user/events/read", token, $"{{\"UpTo\":\"{DateTimeOffset.UtcNow:O}\"}}");
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Refused_Read.StatusCode);
            }

            // Not a valid request: neither, both, too many ids, not JSON, an unknown field only.
            string session = token_Session;
            foreach (string body in new[] { "{}", $"{{\"Ids\":[\"{id_Warning}\"],\"UpTo\":\"{DateTimeOffset.UtcNow:O}\"}}", "{\"Ids\":[]}", $"{{\"Ids\":[{string.Join(",", Enumerable.Range(0, 201).Select(x => $"\"{Guid.NewGuid()}\""))}]}}", "{\"Ids\":[\"not-a-guid\"]}", "{\"UpTo\":\"yesterday\"}", "[1,2]" })
            {
                using HttpResponseMessage httpResponseMessage_Bad = await PostRawAsync(nodeWebAPIHost, "node/user/events/read", session, body);
                Assert.True(httpResponseMessage_Bad.StatusCode == HttpStatusCode.BadRequest, $"{(body.Length > 80 ? body[..80] : body)}: {(int)httpResponseMessage_Bad.StatusCode}");
            }

            using HttpResponseMessage httpResponseMessage_NotJson = await PostRawAsync(nodeWebAPIHost, "node/user/events/read", session, $"ids={id_Warning}", "text/plain");
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, httpResponseMessage_NotJson.StatusCode);
            Assert.Equal("3", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser.UserId} AND read_at IS NULL"));

            // By ids: the account's own event is marked, another account's id is ignored; the answer is the new summary.
            using HttpResponseMessage httpResponseMessage_Read = await PostRawAsync(nodeWebAPIHost, "node/user/events/read", session, $"{{\"Ids\":[\"{id_Warning}\",\"{id_Other}\",\"{Guid.NewGuid()}\"]}}");
            nodeEventSummaryResult = await ReadAsync<NodeEventSummaryResult>(httpResponseMessage_Read);
            Assert.Equal((1, true, true), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE id = '{id_Warning}' AND read_at IS NOT NULL"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE id = '{id_Other}' AND read_at IS NULL"));

            // The same request again changes nothing.
            using HttpResponseMessage httpResponseMessage_Repeat = await PostRawAsync(nodeWebAPIHost, "node/user/events/read", session, $"{{\"Ids\":[\"{id_Warning}\"]}}");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Repeat.StatusCode);

            // Up to a time: everything of the account up to it, and not the account that is not asking.
            using HttpResponseMessage httpResponseMessage_UpTo = await PostRawAsync(nodeWebAPIHost, "node/user/events/read", session, $"{{\"UpTo\":\"{DateTimeOffset.UtcNow.AddMinutes(1):O}\"}}");
            nodeEventSummaryResult = await ReadAsync<NodeEventSummaryResult>(httpResponseMessage_UpTo);
            Assert.Equal((0, false, false), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser.UserId} AND read_at IS NULL"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE recipient_user_id = {nodeUser_Other.UserId} AND read_at IS NULL"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE id = '{id_Info}' AND read_at IS NOT NULL AND id <> '{id_Security}'"));

            // The Assistant header does not change what the session may do.
            using HttpResponseMessage httpResponseMessage_Assistant = await GetEventsAsync(nodeWebAPIHost, "node/user/events/summary", session, DiGi.Node.Constants.HeaderName.SubjectAssistant);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Assistant.StatusCode);
        }

        /// <summary>
        /// Proves <c>GET</c> and <c>POST node/user/notifications/preferences</c> (04 §6, 17 §6): the defaults for a new account, which are seven categories without the Operator one, a write replaces the categories it names, Security cannot be muted and a fresh read shows it, unknown categories and channels and a category given twice answer 400, a token of any scope and no credential answer 401.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserNotificationsController_Preferences()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token_Session = SessionOf(nodeWebAPIHost, nodeUser);

            string Text(NodeNotificationPreferenceSet nodeNotificationPreferenceSet)
            {
                return string.Join(" ", nodeNotificationPreferenceSet.NodeNotificationPreferences!.Select(x => $"{(int)x.Category}:{string.Join(",", x.Channels!.Select(y => (int)y))}"));
            }

            string text_Default = "1:1,2,3 2:1,2,3 3:1,2,3 4:1,2 5:1,2 6:1,2,3 7:";

            using HttpResponseMessage httpResponseMessage_Default = await GetEventsAsync(nodeWebAPIHost, "node/user/notifications/preferences", token_Session);
            Assert.Equal(text_Default, Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Default)));

            // A write: Security asked to be silent stays on, the other categories take what is sent, the rest keep what they had.
            NodeNotificationPreferenceSet nodeNotificationPreferenceSet = new(
            [
                new NodeNotificationPreference(NodeEventCategory.Security, []),
                new NodeNotificationPreference(NodeEventCategory.Jobs, [NodeNotificationChannel.Tray]),
                new NodeNotificationPreference(NodeEventCategory.Info, [NodeNotificationChannel.Bell, NodeNotificationChannel.Email]),
            ]);
            using HttpResponseMessage httpResponseMessage_Write = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/notifications/preferences", token_Session, nodeNotificationPreferenceSet, DiGi.Node.Constants.HeaderName.SubjectAssistant);
            string text_Written = "1:1,2,3 2:1,2,3 3:2 4:1,2 5:1,2 6:1,2,3 7:1,3";
            Assert.Equal(text_Written, Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Write)));

            using HttpResponseMessage httpResponseMessage_Read = await GetEventsAsync(nodeWebAPIHost, "node/user/notifications/preferences", token_Session);
            Assert.Equal(text_Written, Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Read)));

            // Another account is not touched.
            using HttpResponseMessage httpResponseMessage_Other = await GetEventsAsync(nodeWebAPIHost, "node/user/notifications/preferences", SessionOf(nodeWebAPIHost, nodeUser_Other));
            Assert.Equal(text_Default, Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Other)));

            // A channel the version has no name for, kept in the database, is not shown and not lost by a write.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.notification_preference SET preferences = preferences || '{{\"3\":[2,99],\"77\":[2]}}'::jsonb WHERE user_id = {nodeUser.UserId}");
            using HttpResponseMessage httpResponseMessage_Unknown = await GetEventsAsync(nodeWebAPIHost, "node/user/notifications/preferences", token_Session);
            Assert.Equal(text_Written, Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Unknown)));
            using HttpResponseMessage httpResponseMessage_Rewrite = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/notifications/preferences", token_Session, new NodeNotificationPreferenceSet([new NodeNotificationPreference(NodeEventCategory.Jobs, [NodeNotificationChannel.Bell])]));
            Assert.Equal("1:1,2,3 2:1,2,3 3:1 4:1,2 5:1,2 6:1,2,3 7:1,3", Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Rewrite)));
            Assert.Equal("[1, 99]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '3' FROM node.notification_preference WHERE user_id = {nodeUser.UserId}"));
            Assert.Equal("[2]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '77' FROM node.notification_preference WHERE user_id = {nodeUser.UserId}"));

            // Refused bodies.
            foreach (string body in new[]
            {
                "{\"NodeNotificationPreferences\":[{\"Category\":99,\"Channels\":[1]}]}",
                "{\"NodeNotificationPreferences\":[{\"Category\":0,\"Channels\":[1]}]}",
                "{\"NodeNotificationPreferences\":[{\"Category\":3,\"Channels\":[99]}]}",
                "{\"NodeNotificationPreferences\":[{\"Category\":3,\"Channels\":[0]}]}",
                "{\"NodeNotificationPreferences\":[{\"Category\":3,\"Channels\":[1]},{\"Category\":3,\"Channels\":[2]}]}",
                "{\"NodeNotificationPreferences\":[{\"Category\":3,\"Channels\":[\"Bell\"]}]}",
                "[1]",
            })
            {
                using HttpResponseMessage httpResponseMessage_Bad = await PostRawAsync(nodeWebAPIHost, "node/user/notifications/preferences", token_Session, body);
                Assert.True(httpResponseMessage_Bad.StatusCode == HttpStatusCode.BadRequest, $"{body}: {(int)httpResponseMessage_Bad.StatusCode}");
            }

            using HttpResponseMessage httpResponseMessage_NotJson = await PostRawAsync(nodeWebAPIHost, "node/user/notifications/preferences", token_Session, "x", "text/plain");
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, httpResponseMessage_NotJson.StatusCode);
            using HttpResponseMessage httpResponseMessage_Unchanged = await GetEventsAsync(nodeWebAPIHost, "node/user/notifications/preferences", token_Session);
            Assert.Equal("1:1,2,3 2:1,2,3 3:1 4:1,2 5:1,2 6:1,2,3 7:1,3", Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Unchanged)));

            // Only the session: tokens of every scope and no credential are refused.
            foreach (string scope in new[] { DiGi.WebAPI.Constants.AccessTokenScope.NodeRead, DiGi.WebAPI.Constants.AccessTokenScope.OrtoAreaRead })
            {
                string token = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, scope);
                using HttpResponseMessage httpResponseMessage_Get = await GetEventsAsync(nodeWebAPIHost, "node/user/notifications/preferences", token);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Get.StatusCode);
                using HttpResponseMessage httpResponseMessage_Post = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/notifications/preferences", token, nodeNotificationPreferenceSet);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Post.StatusCode);
            }

            using HttpResponseMessage httpResponseMessage_Anonymous = await GetEventsAsync(nodeWebAPIHost, "node/user/notifications/preferences", null);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Anonymous.StatusCode);
        }

        /// <summary>
        /// Proves the Operator category of the preferences (17 §6, D92): an account no setting names is shown the seven other categories on a GET and on the answer of a POST that names Operator, which is stored but never answered; an account of <c>OperatorUserIds</c> is shown eight and its own write is answered; the stored choice of a hidden operator comes back when the account is named again; and emptying the list deletes nothing.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserNotificationsController_OperatorCategory()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Operator = nodeWebAPIHost.UserDirectory.CreateUser();
            string token_NonOperator = SessionOf(nodeWebAPIHost, nodeUser);
            string token_Operator = SessionOf(nodeWebAPIHost, nodeUser_Operator);

            string Text(NodeNotificationPreferenceSet nodeNotificationPreferenceSet)
            {
                return string.Join(" ", nodeNotificationPreferenceSet.NodeNotificationPreferences!.Select(x => $"{(int)x.Category}:{string.Join(",", x.Channels!.Select(y => (int)y))}"));
            }

            async Task<string> ReadPreferencesAsync(string token)
            {
                using HttpResponseMessage httpResponseMessage = await GetEventsAsync(nodeWebAPIHost, "node/user/notifications/preferences", token);
                return Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage));
            }

            string text_Seven = "1:1,2,3 2:1,2,3 3:1,2,3 4:1,2 5:1,2 6:1,2,3 7:";
            string text_Eight = $"{text_Seven} 8:1,3";

            // The Node.json of the host names no operator, so both accounts are shown the seven other categories.
            Assert.Equal(text_Seven, await ReadPreferencesAsync(token_NonOperator));
            Assert.Equal(text_Seven, await ReadPreferencesAsync(token_Operator));

            try
            {
                // A write that names Operator from an account no setting names is stored and never answered.
                using HttpResponseMessage httpResponseMessage_Write = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/notifications/preferences", token_NonOperator, new NodeNotificationPreferenceSet([new NodeNotificationPreference(NodeEventCategory.Operator, [NodeNotificationChannel.Tray, NodeNotificationChannel.Email])]));
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Write.StatusCode);
                Assert.Equal(text_Seven, Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Write)));
                Assert.Equal("[1, 2, 3]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '8' FROM node.notification_preference WHERE user_id = {nodeUser.UserId}"));

                // The account of the list is shown the Operator category with the defaults, the other one still is not, and its stored choice is untouched.
                await WriteAlarmNodeConfigurationAsync($"\"OperatorUserIds\": [{nodeUser_Operator.UserId}]");
                Assert.Equal(text_Eight, await ReadPreferencesAsync(token_Operator));
                Assert.Equal(text_Seven, await ReadPreferencesAsync(token_NonOperator));
                Assert.Equal("[1, 2, 3]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '8' FROM node.notification_preference WHERE user_id = {nodeUser.UserId}"));

                // The write of the operator is answered with the Operator category.
                using HttpResponseMessage httpResponseMessage_Operator = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/notifications/preferences", token_Operator, new NodeNotificationPreferenceSet([new NodeNotificationPreference(NodeEventCategory.Operator, [NodeNotificationChannel.Tray])]));
                Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Operator.StatusCode);
                Assert.Equal($"{text_Seven} 8:1,2", Text(await ReadAsync<NodeNotificationPreferenceSet>(httpResponseMessage_Operator)));
                Assert.Equal($"{text_Seven} 8:1,2", await ReadPreferencesAsync(token_Operator));

                // The stored choice of the account that was not an operator comes back when it is named one.
                await WriteAlarmNodeConfigurationAsync($"\"OperatorUserIds\": [{nodeUser_Operator.UserId}, {nodeUser.UserId}]");
                Assert.Equal($"{text_Seven} 8:1,2,3", await ReadPreferencesAsync(token_NonOperator));

                // Nobody is an operator: both are shown seven categories again and nothing is deleted.
                await WriteAlarmNodeConfigurationAsync("\"OperatorUserIds\": []");
                Assert.Equal(text_Seven, await ReadPreferencesAsync(token_NonOperator));
                Assert.Equal(text_Seven, await ReadPreferencesAsync(token_Operator));
                Assert.Equal("[1, 2, 3]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '8' FROM node.notification_preference WHERE user_id = {nodeUser.UserId}"));
                Assert.Equal("[1, 2]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '8' FROM node.notification_preference WHERE user_id = {nodeUser_Operator.UserId}"));
            }
            finally
            {
                await RestoreAlarmNodeConfigurationAsync();
            }
        }

        /// <summary>
        /// Proves <c>GET node/events</c> (04 §3 and §6): the session of a machine reads the events about that machine only, once for all its owners and without data, in order with a cursor that the heartbeat answers too; the session of another machine reads its own; a user session, a personal access token and no credential answer 401.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeEventsController_OwnMachineOnly()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa_1 = NewNodeKey();
            using ECDsa eCDsa_2 = NewNodeKey();
            Guid nodeId_1 = await PairMachineAsync(nodeWebAPIHost, nodeUser, "First", eCDsa_1);
            Guid nodeId_2 = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Second", eCDsa_2);
            string token_1 = await SessionTokenAsync(nodeWebAPIHost, nodeId_1, eCDsa_1);
            string token_2 = await SessionTokenAsync(nodeWebAPIHost, nodeId_2, eCDsa_2);
            await ExecuteAsync(npgsqlConnection, "DELETE FROM node.event;");

            Guid secret = Guid.NewGuid();
            Guid id_Started = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.JobStarted, NodeEventSeverity.Info, 1, nodeId_1, Guid.NewGuid(), $"{{\"packageName\":\"Solar radiation\",\"input\":\"{secret}\"}}");
            Guid id_Paired = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.NodePaired, NodeEventSeverity.Security, 2, nodeId_1, null, "{\"machineName\":\"First\"}");
            Guid id_Offline = await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.NodeOffline, NodeEventSeverity.Notice, 3, nodeId_2, null, "{\"machineName\":\"Second\"}");
            await InsertEventRouteRowAsync(npgsqlConnection, nodeUser, NodeEventType.SettingChanged, NodeEventSeverity.Notice, 4);

            async Task<HttpResponseMessage> NodeEventsAsync(string route, string? token)
            {
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, route);
                if (token is not null)
                {
                    httpRequestMessage.Headers.Authorization = new("Bearer", token);
                }

                return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
            }

            // Machine 1: its two events, oldest first, nothing of machine 2, no data.
            using HttpResponseMessage httpResponseMessage_1 = await NodeEventsAsync("node/events", token_1);
            string text_1 = await httpResponseMessage_1.Content.ReadAsStringAsync();
            NodeEventsResult nodeEventsResult_1 = (Core.Convert.ToDiGi<NodeEventsResult>(text_1))![0];
            Assert.Equal([id_Started, id_Paired], nodeEventsResult_1.NodeEvents!.Select(x => x.Id));
            Assert.All(nodeEventsResult_1.NodeEvents!, x => Assert.Equal(nodeId_1, x.NodeId));
            Assert.All(nodeEventsResult_1.NodeEvents!, x => Assert.Null(x.DataJson));
            Assert.DoesNotContain(secret.ToString(), text_1);
            Assert.DoesNotContain("Second", text_1);

            // Machine 2: its own only.
            using HttpResponseMessage httpResponseMessage_2 = await NodeEventsAsync("node/events", token_2);
            Assert.Equal([id_Offline], (await ReadAsync<NodeEventsResult>(httpResponseMessage_2)).NodeEvents!.Select(x => x.Id));

            // after and take.
            using HttpResponseMessage httpResponseMessage_After = await NodeEventsAsync($"node/events?after={nodeEventsResult_1.Cursor}", token_1);
            NodeEventsResult nodeEventsResult_After = await ReadAsync<NodeEventsResult>(httpResponseMessage_After);
            Assert.Empty(nodeEventsResult_After.NodeEvents ?? []);
            Assert.Equal(nodeEventsResult_1.Cursor, nodeEventsResult_After.Cursor);
            using HttpResponseMessage httpResponseMessage_Take = await NodeEventsAsync("node/events?take=1", token_1);
            Assert.Equal([id_Started], (await ReadAsync<NodeEventsResult>(httpResponseMessage_Take)).NodeEvents!.Select(x => x.Id));

            // The cursor is what the heartbeat answers for the machine.
            Assert.Equal(await ScalarAsync(npgsqlConnection, "SELECT (extract(epoch FROM max(created_at)) * 1000000)::bigint FROM node.event WHERE node_id = '" + nodeId_1 + "'"), nodeEventsResult_1.Cursor);

            using HttpResponseMessage httpResponseMessage_Negative = await NodeEventsAsync("node/events?after=-1", token_1);
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_Negative.StatusCode);

            // Not the session of a machine.
            foreach (string? token in new string?[] { null, SessionOf(nodeWebAPIHost, nodeUser), nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead), "digi_job_" + Guid.NewGuid().ToString("N") })
            {
                using HttpResponseMessage httpResponseMessage_Refused = await NodeEventsAsync("node/events", token);
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_Refused.StatusCode);
            }
        }
    }
}
