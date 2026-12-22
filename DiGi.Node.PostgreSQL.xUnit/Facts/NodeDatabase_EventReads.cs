using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    // The reads and the writes behind the event routes (04 §6, 17 §7.3): the feed and its cursor, the events of one machine, the summary of the bell, marking as read and the preferences.
    public partial class Facts
    {
        private static readonly DateTimeOffset eventBase = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        // An event written as a row at a chosen second after the base time, so a fact chooses its order, its ties and its serial.
        private static async Task<Guid> InsertEventRowAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, NodeEventType nodeEventType, NodeEventSeverity nodeEventSeverity, int second, Guid? nodeId = null, Guid? jobId = null, string? dataJson = null, NodeEventActor nodeEventActor = NodeEventActor.System)
        {
            Guid result = Guid.NewGuid();

            string value_NodeId = nodeId is null ? "NULL" : $"'{nodeId}'";
            string value_JobId = jobId is null ? "NULL" : $"'{jobId}'";
            string value_Data = dataJson is null ? "NULL" : $"'{dataJson}'::jsonb";

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Event} (id, recipient_user_id, recipient_email, type, severity, actor, node_id, job_id, data, created_at) VALUES ('{result}', {nodeUser.UserId}, '{nodeUser.Email}', {(int)nodeEventType}, {(int)nodeEventSeverity}, {(int)nodeEventActor}, {value_NodeId}, {value_JobId}, {value_Data}, '{eventBase.AddSeconds(second):yyyy-MM-dd HH:mm:ss}+00'::timestamptz);");

            return result;
        }

        private static long Serial(int second)
        {
            return DiGi.Node.Query.NodeEventSerial(eventBase.AddSeconds(second))!.Value;
        }

        /// <summary>
        /// Verifies the feed of an account: its own events only, newest first, the cursor is the serial of the newest one and equals the serial the database computes, <c>after</c> keeps the newer ones, <c>take</c> keeps the newest ones and is clamped, and every event carries its sentence and its data.
        /// </summary>
        [MediumSkippableFact]
        public async Task Events_UserFeed_OrderCursorAndTake()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            Guid nodeId = Guid.NewGuid();
            Guid id_1 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobStarted, NodeEventSeverity.Info, 10, nodeId, Guid.NewGuid(), "{\"packageName\":\"Solar radiation\"}");
            Guid id_2 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobFailed, NodeEventSeverity.Warning, 20, nodeId, Guid.NewGuid(), "{\"packageName\":\"Solar radiation\",\"reason\":12}");
            Guid id_3 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeOffline, NodeEventSeverity.Notice, 30, nodeId, null, "{\"machineName\":\"Studio PC\"}");
            Guid id_4 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodePaired, NodeEventSeverity.Security, 40, nodeId, null, "{\"machineName\":\"Studio PC\"}");
            Guid id_5 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.SettingChanged, NodeEventSeverity.Notice, 50);
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Stranger, NodeEventType.JobFailed, NodeEventSeverity.Warning, 60);

            NodeEventsResult nodeEventsResult = (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId))!;
            List<NodeEvent> nodeEvents = nodeEventsResult.NodeEvents!;
            Assert.Equal([id_5, id_4, id_3, id_2, id_1], nodeEvents.Select(x => x.Id));

            // The cursor is the serial of the newest event, in the database's own arithmetic.
            Assert.Equal(Serial(50).ToString(CultureInfo.InvariantCulture), nodeEventsResult.Cursor);
            Assert.Equal(await ScalarAsync(npgsqlConnection, $"SELECT (extract(epoch FROM max(created_at)) * 1000000)::bigint FROM {TableName.Event} WHERE recipient_user_id = {nodeUser_Reader.UserId}"), nodeEventsResult.Cursor);

            // Every event has its sentence, its data and its times.
            NodeEvent nodeEvent_Failed = nodeEvents[3];
            Assert.Equal((NodeEventType.JobFailed, NodeEventSeverity.Warning, NodeEventActor.System, nodeId), (nodeEvent_Failed.Type, nodeEvent_Failed.Severity, nodeEvent_Failed.Actor, nodeEvent_Failed.NodeId));
            Assert.Equal("Job 'Solar radiation' failed: the script stopped unexpectedly. The log tells more.", nodeEvent_Failed.Text);
            Assert.Contains("Solar radiation", nodeEvent_Failed.DataJson);
            Assert.Equal(eventBase.AddSeconds(20), nodeEvent_Failed.CreatedAt);
            Assert.Null(nodeEvent_Failed.ReadAt);
            Assert.Null(nodeEvent_Failed.ResolvedAt);
            Assert.Null(nodeEvents[0].DataJson);
            Assert.All(nodeEvents, x => Assert.False(string.IsNullOrWhiteSpace(x.Text)));

            // after keeps the newer ones; the stranger's event at second 60 is never in it.
            NodeEventsResult nodeEventsResult_After = (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, Serial(30)))!;
            Assert.Equal([id_5, id_4], nodeEventsResult_After.NodeEvents!.Select(x => x.Id));
            Assert.Equal(Serial(50).ToString(CultureInfo.InvariantCulture), nodeEventsResult_After.Cursor);

            // Nothing newer: no event, and the cursor stays where the caller was; the cursor of an empty feed is 0.
            NodeEventsResult nodeEventsResult_None = (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, Serial(50)))!;
            Assert.Empty(nodeEventsResult_None.NodeEvents ?? []);
            Assert.Equal(Serial(50).ToString(CultureInfo.InvariantCulture), nodeEventsResult_None.Cursor);
            NodeEventsResult nodeEventsResult_Empty = (await npgsqlConnection.NodeUserEventsAsync(1999))!;
            Assert.Empty(nodeEventsResult_Empty.NodeEvents ?? []);
            Assert.Equal("0", nodeEventsResult_Empty.Cursor);

            // take keeps the newest and is clamped to 1..200.
            Assert.Equal([id_5, id_4], (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, take: 2))!.NodeEvents!.Select(x => x.Id));
            Assert.Single((await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, take: 0))!.NodeEvents!);
            Assert.Equal(5, (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, take: 100000))!.NodeEvents!.Count);

            Assert.Null(await ((NpgsqlConnection?)null).NodeUserEventsAsync(nodeUser_Reader.UserId));
        }

        /// <summary>
        /// Verifies the paging back of the feed: the pages of the older cursor give every event once, also where events share their time, the last page has no older cursor, and the filters and <c>after</c> still hold.
        /// </summary>
        [MediumSkippableFact]
        public async Task Events_UserFeed_Older()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            // Three events of one time, as the sweep writes them in one transaction, between two others.
            Guid nodeId = Guid.NewGuid();
            Guid id_1 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeOffline, NodeEventSeverity.Notice, 10, nodeId);
            List<Guid> ids_Tied = [];
            for (int i = 0; i < 3; i++)
            {
                ids_Tied.Add(await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobInterrupted, NodeEventSeverity.Warning, 20, nodeId, Guid.NewGuid()));
            }

            Guid id_5 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.SettingChanged, NodeEventSeverity.Notice, 30);
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Stranger, NodeEventType.JobFailed, NodeEventSeverity.Warning, 5);

            List<Guid> ids_All = (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId))!.NodeEvents!.ConvertAll(x => x.Id);
            Assert.Equal(5, ids_All.Count);
            Assert.Equal(ids_Tied.ToHashSet(), ids_All.GetRange(1, 3).ToHashSet());

            // A page of every size walks the whole feed in the same order, without a gap or a repeat.
            for (int take = 1; take <= 5; take++)
            {
                List<Guid> ids = [];
                string? before = null;
                do
                {
                    NodeEventsResult nodeEventsResult = (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, take: take, before: before))!;
                    ids.AddRange(nodeEventsResult.NodeEvents!.Select(x => x.Id));
                    before = nodeEventsResult.OlderCursor;
                }
                while (before is not null && ids.Count <= ids_All.Count);

                Assert.Equal(ids_All, ids);
            }

            // Exactly as many as asked for is the last page.
            Assert.Null((await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, take: 5))!.OlderCursor);
            Assert.Null((await npgsqlConnection.NodeUserEventsAsync(1999))!.OlderCursor);

            // The filters hold on an older page, and after keeps its lower end.
            string? before_Newest = (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, take: 1))!.OlderCursor;
            Assert.Equal([id_1], (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, nodeEventCategory: NodeEventCategory.Machines, before: before_Newest))!.NodeEvents!.Select(x => x.Id));
            Assert.Equal(ids_All.GetRange(1, 3), (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, Serial(10), before: before_Newest))!.NodeEvents!.Select(x => x.Id));
            Assert.Equal(id_5, ids_All[0]);

            // A text that is no cursor reads nothing.
            Assert.Empty((await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, before: "abc"))!.NodeEvents ?? []);
        }

        /// <summary>
        /// Verifies the filters of the feed: machine, job and category, and that the events of severity Security can be left out, as for a personal access token, while the same call without the switch returns them.
        /// </summary>
        [MediumSkippableFact]
        public async Task Events_UserFeed_Filters()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            Guid nodeId_1 = Guid.NewGuid();
            Guid nodeId_2 = Guid.NewGuid();
            Guid jobId = Guid.NewGuid();
            Guid id_Started = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobStarted, NodeEventSeverity.Info, 10, nodeId_1, jobId);
            Guid id_Failed = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobFailed, NodeEventSeverity.Warning, 20, nodeId_1, jobId);
            Guid id_Interrupted = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobInterrupted, NodeEventSeverity.Warning, 30, nodeId_2, Guid.NewGuid());
            Guid id_Offline = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeOffline, NodeEventSeverity.Notice, 40, nodeId_2);
            Guid id_Paired = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodePaired, NodeEventSeverity.Security, 50, nodeId_2);
            Guid id_Sandbox = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeSandboxFailed, NodeEventSeverity.Decision, 60, nodeId_1);
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Stranger, NodeEventType.JobFailed, NodeEventSeverity.Warning, 70, nodeId_1, jobId);

            async Task<List<Guid>> IdsAsync(Guid? nodeId = null, Guid? jobId_Filter = null, NodeEventCategory? nodeEventCategory = null, bool excludeSecurity = false)
            {
                return [.. (await npgsqlConnection.NodeUserEventsAsync(nodeUser_Reader.UserId, nodeId: nodeId, jobId: jobId_Filter, nodeEventCategory: nodeEventCategory, excludeSecurity: excludeSecurity))!.NodeEvents!.Select(x => x.Id)];
            }

            Assert.Equal([id_Sandbox, id_Failed, id_Started], await IdsAsync(nodeId: nodeId_1));
            Assert.Equal([id_Paired, id_Offline, id_Interrupted], await IdsAsync(nodeId: nodeId_2));
            Assert.Equal([id_Failed, id_Started], await IdsAsync(jobId_Filter: jobId));
            Assert.Equal([id_Failed, id_Started], await IdsAsync(nodeId_1, jobId));
            Assert.Empty(await IdsAsync(nodeId_2, jobId));
            Assert.Empty(await IdsAsync(nodeId: Guid.NewGuid()));

            // The categories of 17 §6, by the same mapping as the preferences use.
            Assert.Equal([id_Paired], await IdsAsync(nodeEventCategory: NodeEventCategory.Security));
            Assert.Equal([id_Sandbox], await IdsAsync(nodeEventCategory: NodeEventCategory.Decisions));
            Assert.Equal([id_Failed], await IdsAsync(nodeEventCategory: NodeEventCategory.Jobs));
            Assert.Equal([id_Interrupted], await IdsAsync(nodeEventCategory: NodeEventCategory.Interruptions));
            Assert.Equal([id_Offline], await IdsAsync(nodeEventCategory: NodeEventCategory.Machines));
            Assert.Equal([id_Started], await IdsAsync(nodeEventCategory: NodeEventCategory.Info));
            Assert.Empty(await IdsAsync(nodeEventCategory: NodeEventCategory.Sharing));
            Assert.Empty(await IdsAsync(nodeEventCategory: NodeEventCategory.Operator));
            Assert.Equal([id_Failed], await IdsAsync(nodeId_1, jobId, NodeEventCategory.Jobs));

            // A token never gets Security; the same call without the switch does.
            Assert.Contains(id_Paired, await IdsAsync());
            Assert.Equal([id_Sandbox, id_Offline, id_Interrupted, id_Failed, id_Started], await IdsAsync(excludeSecurity: true));
            Assert.Empty(await IdsAsync(nodeEventCategory: NodeEventCategory.Security, excludeSecurity: true));
            Assert.DoesNotContain(id_Paired, await IdsAsync(nodeId: nodeId_2, excludeSecurity: true));
        }

        /// <summary>
        /// Verifies which machine and job an account knows for the feed filter: through a grant or a job of its own, or through an event it was told, never another account's machine or job.
        /// </summary>
        [MediumSkippableFact]
        public async Task Events_UserFeed_KnownSubjects()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            Guid nodeId_Own = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Reader);
            Guid nodeId_Other = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Stranger);
            Guid nodeId_Gone = Guid.NewGuid();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId_Own = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Reader, packageId);
            Guid jobId_Other = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Stranger, packageId);
            Guid jobId_Gone = Guid.NewGuid();
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeRemoved, NodeEventSeverity.Security, 10, nodeId_Gone, jobId_Gone);

            Assert.True(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, null, null));
            Assert.True(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, nodeId_Own, null));
            Assert.True(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, null, jobId_Own));
            Assert.True(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, nodeId_Own, jobId_Own));

            // A machine that was removed and a job that was deleted are still the account's through the events it was told.
            Assert.True(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, nodeId_Gone, jobId_Gone));

            Assert.False(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, nodeId_Other, null));
            Assert.False(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, null, jobId_Other));
            Assert.False(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, nodeId_Own, jobId_Other));
            Assert.False(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, Guid.NewGuid(), null));
            Assert.False(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Stranger.UserId, nodeId_Own, null));

            // A grant of the account that was not accepted yet still names the machine: an invitation tells it.
            await AddGrantAsync(npgsqlConnection, nodeId_Other, nodeUser_Reader, isAccepted: false);
            Assert.True(await npgsqlConnection.HasNodeEventSubjectAsync(nodeUser_Reader.UserId, nodeId_Other, null));

            Assert.Null(await ((NpgsqlConnection?)null).HasNodeEventSubjectAsync(nodeUser_Reader.UserId, null, null));
        }

        /// <summary>
        /// Verifies the events of one machine: only that machine's, told to its active owners, one for the owners together, without data and read times, oldest first after a cursor; a page that is cut keeps the events of its last serial; the cursor of the last page is the serial the heartbeat answers, also when the newest event is one the machine may not see.
        /// </summary>
        [MediumSkippableFact]
        public async Task Events_MachineFeed()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            NodeUser nodeUser_Owner2 = new(1003, "owner2@example.test");
            NodeUser nodeUser_Removed = new(1004, "removed@example.test");
            Guid nodeId = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Reader);
            Guid nodeId_Other = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Reader);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.NodeAccess} (id, node_id, user_id, email, role, accepted_at) VALUES (gen_random_uuid(), '{nodeId}', {nodeUser_Owner2.UserId}, '{nodeUser_Owner2.Email}', {(int)NodeAccessRole.Owner}, now());");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.NodeAccess} (id, node_id, user_id, email, role, accepted_at, revoked_at) VALUES (gen_random_uuid(), '{nodeId}', {nodeUser_Removed.UserId}, '{nodeUser_Removed.Email}', {(int)NodeAccessRole.Owner}, now(), now());");
            await AddGrantAsync(npgsqlConnection, nodeId, nodeUser_Stranger);
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Event};");

            Guid jobId = Guid.NewGuid();
            Guid secret = Guid.NewGuid();

            // One event told to both owners at the same time is one event; the data is not for the machine.
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeOffline, NodeEventSeverity.Notice, 10, nodeId, null, "{\"machineName\":\"Studio PC\"}");
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Owner2, NodeEventType.NodeOffline, NodeEventSeverity.Notice, 10, nodeId, null, "{\"machineName\":\"Studio PC\"}");
            Guid id_Started = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobStarted, NodeEventSeverity.Info, 20, nodeId, jobId, $"{{\"packageName\":\"Solar radiation\",\"inputJson\":\"{secret}\"}}");
            Guid id_Paired = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodePaired, NodeEventSeverity.Security, 30, nodeId, null, "{\"machineName\":\"Studio PC\"}");

            // Not for the machine: another machine's events, an event of a member, of an owner that was removed, and one without a machine.
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeOffline, NodeEventSeverity.Notice, 15, nodeId_Other);
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Stranger, NodeEventType.JobFailed, NodeEventSeverity.Warning, 25, nodeId, Guid.NewGuid(), $"{{\"packageName\":\"Mine\",\"inputJson\":\"{secret}\"}}");
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Removed, NodeEventType.NodeUpdated, NodeEventSeverity.Info, 27, nodeId);
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.SettingChanged, NodeEventSeverity.Notice, 28);

            NodeEventsResult nodeEventsResult = (await npgsqlConnection.NodeMachineEventsAsync(nodeId))!;
            List<NodeEvent> nodeEvents = nodeEventsResult.NodeEvents!;
            Assert.Equal([NodeEventType.NodeOffline, NodeEventType.JobStarted, NodeEventType.NodePaired], nodeEvents.Select(x => x.Type));
            Assert.Equal([id_Started, id_Paired], nodeEvents.Skip(1).Select(x => x.Id));
            Assert.All(nodeEvents, x => Assert.Equal(nodeId, x.NodeId));
            Assert.All(nodeEvents, x => Assert.Null(x.DataJson));
            Assert.All(nodeEvents, x => Assert.Null(x.ReadAt));
            Assert.All(nodeEvents, x => Assert.Null(x.ResolvedAt));
            Assert.Equal("Machine 'Studio PC' has been offline for more than 24 hours.", nodeEvents[0].Text);
            Assert.Equal("Job 'Solar radiation' started.", nodeEvents[1].Text);
            Assert.DoesNotContain(secret.ToString(), Core.Convert.ToSystem_String(nodeEventsResult)!);
            Assert.DoesNotContain("Mine", Core.Convert.ToSystem_String(nodeEventsResult)!);

            // The last page holds the serial the heartbeat answers.
            Assert.Equal((await npgsqlConnection.NodeEventSerialAsync(nodeId))!.Value.ToString(CultureInfo.InvariantCulture), nodeEventsResult.Cursor);
            Assert.Equal(Serial(30).ToString(CultureInfo.InvariantCulture), nodeEventsResult.Cursor);

            // after: the cursor of the member's newer event is the heartbeat's number, though the machine sees nothing of it.
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Stranger, NodeEventType.JobFailed, NodeEventSeverity.Warning, 40, nodeId, Guid.NewGuid());
            NodeEventsResult nodeEventsResult_After = (await npgsqlConnection.NodeMachineEventsAsync(nodeId, Serial(30)))!;
            Assert.Empty(nodeEventsResult_After.NodeEvents ?? []);
            Assert.Equal(Serial(40).ToString(CultureInfo.InvariantCulture), nodeEventsResult_After.Cursor);
            Assert.Equal((await npgsqlConnection.NodeEventSerialAsync(nodeId))!.Value.ToString(CultureInfo.InvariantCulture), nodeEventsResult_After.Cursor);
            Assert.Equal([id_Paired], (await npgsqlConnection.NodeMachineEventsAsync(nodeId, Serial(20)))!.NodeEvents!.Select(x => x.Id));

            // A page that is cut continues from its last event, and keeps the events that share that serial.
            Guid id_Tie_1 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeUpdated, NodeEventSeverity.Info, 50, nodeId);
            Guid id_Tie_2 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeRenamed, NodeEventSeverity.Info, 50, nodeId);
            Guid id_Last = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeUnused, NodeEventSeverity.Notice, 60, nodeId);

            NodeEventsResult nodeEventsResult_Page_1 = (await npgsqlConnection.NodeMachineEventsAsync(nodeId, Serial(30), 1))!;
            Assert.Equal(new[] { id_Tie_1, id_Tie_2 }.Order(), nodeEventsResult_Page_1.NodeEvents!.Select(x => x.Id).Order());
            Assert.Equal(Serial(50).ToString(CultureInfo.InvariantCulture), nodeEventsResult_Page_1.Cursor);
            NodeEventsResult nodeEventsResult_Page_2 = (await npgsqlConnection.NodeMachineEventsAsync(nodeId, long.Parse(nodeEventsResult_Page_1.Cursor!, CultureInfo.InvariantCulture), 1))!;
            Assert.Equal([id_Last], nodeEventsResult_Page_2.NodeEvents!.Select(x => x.Id));
            Assert.Equal(Serial(60).ToString(CultureInfo.InvariantCulture), nodeEventsResult_Page_2.Cursor);

            // A machine with no event, and no connection.
            NodeEventsResult nodeEventsResult_None = (await npgsqlConnection.NodeMachineEventsAsync(Guid.NewGuid()))!;
            Assert.Empty(nodeEventsResult_None.NodeEvents ?? []);
            Assert.Equal("0", nodeEventsResult_None.Cursor);
            Assert.Null(await ((NpgsqlConnection?)null).NodeMachineEventsAsync(nodeId));
        }

        /// <summary>
        /// Verifies marking as read: by ids or up to a time, only the account's own events, an id of another account is ignored, the time of an event that was read does not move, and neither ids nor a time marks nothing.
        /// </summary>
        [MediumSkippableFact]
        public async Task Events_MarkRead()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            Guid id_1 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobFailed, NodeEventSeverity.Warning, 10);
            Guid id_2 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobFailed, NodeEventSeverity.Warning, 20);
            Guid id_3 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobFailed, NodeEventSeverity.Warning, 30);
            Guid id_4 = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodePaired, NodeEventSeverity.Security, 40);
            Guid id_Stranger = await InsertEventRowAsync(npgsqlConnection, nodeUser_Stranger, NodeEventType.JobFailed, NodeEventSeverity.Warning, 10);

            async Task<List<Guid>> UnreadAsync(NodeUser nodeUser)
            {
                return [.. (await npgsqlConnection.NodeUserEventsAsync(nodeUser.UserId))!.NodeEvents!.Where(x => x.ReadAt is null).Select(x => x.Id)];
            }

            // An id of the account's and one of another account's: only the first is marked, the second is ignored without a word.
            Assert.Equal(1, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, [id_1, id_Stranger, Guid.NewGuid()], null));
            Assert.Equal([id_4, id_3, id_2], await UnreadAsync(nodeUser_Reader));
            Assert.Equal([id_Stranger], await UnreadAsync(nodeUser_Stranger));

            // The time of an event that was read does not move, and a repeat marks nothing.
            string readAt = (await ScalarAsync(npgsqlConnection, $"SELECT read_at FROM {TableName.Event} WHERE id = '{id_1}'"))!;
            await Task.Delay(20);
            Assert.Equal(0, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, [id_1], null));
            Assert.Equal(readAt, await ScalarAsync(npgsqlConnection, $"SELECT read_at FROM {TableName.Event} WHERE id = '{id_1}'"));

            // upTo is inclusive and the account's own.
            Assert.Equal(2, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, null, eventBase.AddSeconds(30)));
            Assert.Equal([id_4], await UnreadAsync(nodeUser_Reader));
            Assert.Equal([id_Stranger], await UnreadAsync(nodeUser_Stranger));

            // Neither ids nor a time marks nothing; no connection says so.
            Assert.Equal(0, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, null, null));
            Assert.Equal(0, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, [], null));
            Assert.Equal([id_4], await UnreadAsync(nodeUser_Reader));
            Assert.Equal(-1, await ((NpgsqlConnection?)null).MarkNodeEventsReadAsync(nodeUser_Reader.UserId, [id_4], null));

            // A time and ids together mark both.
            Assert.Equal(1, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, [id_4], eventBase));
            Assert.Empty(await UnreadAsync(nodeUser_Reader));
        }

        /// <summary>
        /// Verifies the summary of the bell: only unread events of severity Warning and above count, a resolved decision does not, a decision or a Security event pins the bell, and the page keeps polling while the account has an unread event, a machine, an invitation or a job - and asks once for an account with none of them.
        /// </summary>
        [MediumSkippableFact]
        public async Task Events_Summary()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            // Nothing at all: no event, no machine, no job.
            NodeEventSummaryResult nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((0, false, false), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            // Events of severity Info and Notice are unread but do not count; they make the page poll.
            Guid id_Info = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobStarted, NodeEventSeverity.Info, 10);
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobSucceeded, NodeEventSeverity.Notice, 20);
            nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((0, false, true), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));
            Assert.Equal(1, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, [id_Info], null));
            await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, null, eventBase.AddSeconds(20));
            nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((0, false, false), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            // A warning counts and does not pin.
            Guid id_Warning = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.JobFailed, NodeEventSeverity.Warning, 30);
            nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((1, false, true), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            // A decision and a Security event count and pin.
            Guid id_Decision = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodeSandboxFailed, NodeEventSeverity.Decision, 40);
            Guid id_Security = await InsertEventRowAsync(npgsqlConnection, nodeUser_Reader, NodeEventType.NodePaired, NodeEventSeverity.Security, 50);
            nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((3, true, true), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            // A resolved decision no longer waits, read or not.
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Event} SET resolved_at = now() WHERE id = '{id_Decision}'");
            nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((2, true, true), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            // Reading the Security event unpins the bell; the warning still counts.
            Assert.Equal(1, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, [id_Security], null));
            nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((1, false, true), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));
            Assert.Equal(2, await npgsqlConnection.MarkNodeEventsReadAsync(nodeUser_Reader.UserId, [id_Warning, id_Decision], null));
            nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((0, false, false), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            // The events of another account are not this account's.
            await InsertEventRowAsync(npgsqlConnection, nodeUser_Stranger, NodeEventType.NodePaired, NodeEventSeverity.Security, 60);
            nodeEventSummaryResult = (await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!;
            Assert.Equal((0, false, false), (nodeEventSummaryResult.Unread, nodeEventSummaryResult.Pinned, nodeEventSummaryResult.Poll));

            // A machine, an invitation and a job make the page poll.
            Guid nodeId = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Stranger);
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Event};");
            Assert.False((await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!.Poll);
            await AddGrantAsync(npgsqlConnection, nodeId, nodeUser_Reader, isAccepted: false);
            Assert.True((await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!.Poll);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NodeAccess} SET revoked_at = now() WHERE user_id = {nodeUser_Reader.UserId}");
            Assert.False((await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!.Poll);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Reader, await InsertTestPackageAsync(npgsqlConnection));
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Event};");
            Assert.True((await npgsqlConnection.NodeEventSummaryAsync(nodeUser_Reader.UserId))!.Poll);

            Assert.Null(await ((NpgsqlConnection?)null).NodeEventSummaryAsync(nodeUser_Reader.UserId));
        }

        /// <summary>
        /// Verifies the notification preferences: the defaults of 17 §6 while nothing is stored, a stored category replaces its default and the others keep theirs, Security cannot be muted whatever is written and what was stored by other means, a channel and a category this version has no name for are kept when the account writes again (D63), and accounts do not see each other's.
        /// </summary>
        [MediumSkippableFact]
        public async Task Events_Preferences()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            string Text(IEnumerable<NodeNotificationPreference> nodeNotificationPreferences)
            {
                return string.Join(" ", nodeNotificationPreferences.Select(x => $"{(int)x.Category}:{string.Join(",", x.Channels!.Select(y => (int)y))}"));
            }

            string text_Default = "1:1,2,3 2:1,2,3 3:1,2,3 4:1,2 5:1,2 6:1,2,3 7: 8:1,3";

            // Nothing stored: the defaults, and the table without a row of its own.
            Assert.Equal(text_Default, Text((await npgsqlConnection.NodeNotificationPreferencesAsync(nodeUser_Reader.UserId))!));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NotificationPreference));

            // Writing nothing stores nothing.
            Assert.True(await npgsqlConnection.SetNodeNotificationPreferencesAsync(nodeUser_Reader.UserId, null));
            Assert.True(await npgsqlConnection.SetNodeNotificationPreferencesAsync(nodeUser_Reader.UserId, [new NodeNotificationPreference(NodeEventCategory.Undefined, [NodeNotificationChannel.Bell])]));
            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.NotificationPreference));

            // Security cannot be muted: asked for nothing, it keeps the bell, the tray and e-mail; the other categories take what is sent.
            Assert.True(await npgsqlConnection.SetNodeNotificationPreferencesAsync(nodeUser_Reader.UserId,
            [
                new NodeNotificationPreference(NodeEventCategory.Security, []),
                new NodeNotificationPreference(NodeEventCategory.Decisions, [NodeNotificationChannel.Email]),
                new NodeNotificationPreference(NodeEventCategory.Jobs, [NodeNotificationChannel.Tray, NodeNotificationChannel.Tray]),
                new NodeNotificationPreference(NodeEventCategory.Machines, []),
                new NodeNotificationPreference(NodeEventCategory.Info, [NodeNotificationChannel.Tray, NodeNotificationChannel.Undefined]),
            ]));
            Assert.Equal("1:1,2,3 2:1,2,3 3:2 4:1,2 5: 6:1,2,3 7:2 8:1,3", Text((await npgsqlConnection.NodeNotificationPreferencesAsync(nodeUser_Reader.UserId))!));
            Assert.Equal(text_Default, Text((await npgsqlConnection.NodeNotificationPreferencesAsync(nodeUser_Stranger.UserId))!));

            // What is stored for Security holds the channels that cannot be muted, so a reader of the table sees them too.
            Assert.Equal("[1, 2, 3]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '1' FROM {TableName.NotificationPreference} WHERE user_id = {nodeUser_Reader.UserId}"));

            // A later write changes the categories it names and keeps the others.
            Assert.True(await npgsqlConnection.SetNodeNotificationPreferencesAsync(nodeUser_Reader.UserId, [new NodeNotificationPreference(NodeEventCategory.Jobs, [NodeNotificationChannel.Bell, NodeNotificationChannel.Email])]));
            Assert.Equal("1:1,2,3 2:1,2,3 3:1,3 4:1,2 5: 6:1,2,3 7:2 8:1,3", Text((await npgsqlConnection.NodeNotificationPreferencesAsync(nodeUser_Reader.UserId))!));

            // A row stored by other means that mutes Security is read with the channels on.
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NotificationPreference} SET preferences = preferences || '{{\"1\":[],\"2\":[]}}'::jsonb WHERE user_id = {nodeUser_Reader.UserId}");
            Assert.Equal("1:1,2,3 2:1,2 3:1,3 4:1,2 5: 6:1,2,3 7:2 8:1,3", Text((await npgsqlConnection.NodeNotificationPreferencesAsync(nodeUser_Reader.UserId))!));

            // A channel and a category of a later version: read with the rest, and kept when the account writes the category again.
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.NotificationPreference} SET preferences = preferences || '{{\"3\":[1,99],\"77\":[2,99]}}'::jsonb WHERE user_id = {nodeUser_Reader.UserId}");
            Assert.Equal("1:1,2,3 2:1,2 3:1,99 4:1,2 5: 6:1,2,3 7:2 8:1,3 77:2,99", Text((await npgsqlConnection.NodeNotificationPreferencesAsync(nodeUser_Reader.UserId))!));

            Assert.True(await npgsqlConnection.SetNodeNotificationPreferencesAsync(nodeUser_Reader.UserId, [new NodeNotificationPreference(NodeEventCategory.Jobs, [NodeNotificationChannel.Tray])]));
            Assert.Equal("1:1,2,3 2:1,2 3:2,99 4:1,2 5: 6:1,2,3 7:2 8:1,3 77:2,99", Text((await npgsqlConnection.NodeNotificationPreferencesAsync(nodeUser_Reader.UserId))!));
            Assert.Equal("[2, 99]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '3' FROM {TableName.NotificationPreference} WHERE user_id = {nodeUser_Reader.UserId}"));
            Assert.Equal("[2, 99]", await ScalarAsync(npgsqlConnection, $"SELECT preferences -> '77' FROM {TableName.NotificationPreference} WHERE user_id = {nodeUser_Reader.UserId}"));

            // The row of another account is its own.
            Assert.True(await npgsqlConnection.SetNodeNotificationPreferencesAsync(nodeUser_Stranger.UserId, [new NodeNotificationPreference(NodeEventCategory.Info, [NodeNotificationChannel.Bell])]));
            Assert.Equal("1:1,2,3 2:1,2,3 3:1,2,3 4:1,2 5:1,2 6:1,2,3 7:1 8:1,3", Text((await npgsqlConnection.NodeNotificationPreferencesAsync(nodeUser_Stranger.UserId))!));
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.NotificationPreference));

            // No connection says so.
            Assert.Null(await ((NpgsqlConnection?)null).NodeNotificationPreferencesAsync(nodeUser_Reader.UserId));
            Assert.False(await ((NpgsqlConnection?)null).SetNodeNotificationPreferencesAsync(nodeUser_Reader.UserId, null));
        }
    }
}
