using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Constants;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// The first read starts 30 days back and tells nothing of what existed then; the list is newest first; later only the events that deserve a toast are told, once; nothing is asked when the serial did not move.
        /// </summary>
        [Fact]
        public async Task NodeEventFeed_FirstReadIsHistoryAndLaterEventsAreToldOnce()
        {
            using NodeEventHarness nodeEventHarness = new();
            nodeEventHarness.Add(TimeSpan.FromDays(-40), NodeEventSeverity.Security);
            NodeEvent nodeEvent_Old = nodeEventHarness.Add(TimeSpan.FromDays(-2), NodeEventSeverity.Security);
            NodeEvent nodeEvent_New = nodeEventHarness.Add(TimeSpan.FromHours(-1), NodeEventSeverity.Decision);
            NodeEventFeed nodeEventFeed = nodeEventHarness.Feed();

            Assert.Null(nodeEventFeed.NodeEvents());
            Assert.Null(nodeEventFeed.IsRead);
            Assert.True(nodeEventFeed.IsBehind(0));

            Assert.Empty(await nodeEventFeed.UpdateAsync(Serial(nodeEvent_New), false));

            Assert.True(nodeEventFeed.IsRead);
            Assert.False(nodeEventFeed.IsBehind(Serial(nodeEvent_New)));
            Assert.Equal([nodeEvent_New.Id, nodeEvent_Old.Id], nodeEventFeed.NodeEvents()!.Select(x => x.Id));

            (string method, string query, string? authorization, bool hasBody) = Assert.Single(nodeEventHarness.Server.Requests);
            Assert.Equal("GET", method);
            Assert.False(hasBody);
            Assert.Equal("Bearer digi_node_1", authorization);
            Assert.Equal($"?after={DiGi.Node.Query.NodeEventSerial(nodeEventHarness.Clock.UtcNow - Timing.EventRetention)}&take={DiGi.Node.Constants.Limit.MaxTake}", query);

            NodeEvent nodeEvent_Warning = nodeEventHarness.Add(TimeSpan.FromMinutes(1), NodeEventSeverity.Warning);
            NodeEvent nodeEvent_Info = nodeEventHarness.Add(TimeSpan.FromMinutes(2), NodeEventSeverity.Info);
            nodeEventHarness.Clock.UtcNow += TimeSpan.FromMinutes(3);
            Assert.True(nodeEventFeed.IsBehind(Serial(nodeEvent_Info)));

            Assert.Equal(nodeEvent_Warning.Id, Assert.Single(await nodeEventFeed.UpdateAsync(Serial(nodeEvent_Info), false)).Id);
            Assert.Equal(nodeEvent_Info.Id, nodeEventFeed.NodeEvents()![0].Id);
            Assert.Equal(4, nodeEventFeed.NodeEvents()!.Count);

            Assert.Empty(await nodeEventFeed.UpdateAsync(Serial(nodeEvent_Info), false));
            Assert.Equal(2, nodeEventHarness.Server.Requests.Count);
        }

        /// <summary>
        /// A machine without events reads as an empty list, and its first event afterwards is told.
        /// </summary>
        [Fact]
        public async Task NodeEventFeed_NoEventsThenTheFirstOne()
        {
            using NodeEventHarness nodeEventHarness = new();
            NodeEventFeed nodeEventFeed = nodeEventHarness.Feed();

            Assert.Empty(await nodeEventFeed.UpdateAsync(0, false));
            Assert.NotNull(nodeEventFeed.NodeEvents());
            Assert.Empty(nodeEventFeed.NodeEvents()!);

            NodeEvent nodeEvent = nodeEventHarness.Add(TimeSpan.FromMinutes(1), NodeEventSeverity.Security);
            nodeEventHarness.Clock.UtcNow += TimeSpan.FromMinutes(2);

            Assert.Equal(nodeEvent.Id, Assert.Single(await nodeEventFeed.UpdateAsync(Serial(nodeEvent), false)).Id);
        }

        /// <summary>
        /// Pages are read until the serial is reached: a paged history is never told, and paged new events are told oldest first.
        /// </summary>
        [Fact]
        public async Task NodeEventFeed_ReadsPageByPage()
        {
            using NodeEventHarness nodeEventHarness = new();
            nodeEventHarness.Server.PageSize = 2;
            for (int i = 7; i > 0; i--)
            {
                nodeEventHarness.Add(TimeSpan.FromHours(-i), NodeEventSeverity.Security);
            }

            NodeEventFeed nodeEventFeed = nodeEventHarness.Feed();

            Assert.Empty(await nodeEventFeed.UpdateAsync(Serial(nodeEventHarness.Server.NodeEvents[^1]), false));
            Assert.Equal(4, nodeEventHarness.Server.Requests.Count);
            Assert.Equal(7, nodeEventFeed.NodeEvents()!.Count);

            List<Guid> ids = [.. Enumerable.Range(1, 5).Select(x => nodeEventHarness.Add(TimeSpan.FromMinutes(x)).Id)];
            nodeEventHarness.Clock.UtcNow += TimeSpan.FromMinutes(10);

            Assert.Equal(ids, (await nodeEventFeed.UpdateAsync(Serial(nodeEventHarness.Server.NodeEvents[^1]), false)).Select(x => x.Id));
            Assert.Equal(7, nodeEventHarness.Server.Requests.Count);
            Assert.Equal(12, nodeEventFeed.NodeEvents()!.Count);
        }

        /// <summary>
        /// A page that fails in the middle keeps what was read; the next update reads the rest and tells nothing twice.
        /// </summary>
        [Fact]
        public async Task NodeEventFeed_AFailedPageIsReadAgainLater()
        {
            using NodeEventHarness nodeEventHarness = new();
            NodeEventFeed nodeEventFeed = nodeEventHarness.Feed();
            await nodeEventFeed.UpdateAsync(0, false);

            nodeEventHarness.Server.PageSize = 2;
            List<Guid> ids = [.. Enumerable.Range(1, 5).Select(x => nodeEventHarness.Add(TimeSpan.FromMinutes(x)).Id)];
            nodeEventHarness.Clock.UtcNow += TimeSpan.FromMinutes(10);
            long serial = Serial(nodeEventHarness.Server.NodeEvents[^1]);
            nodeEventHarness.Server.Failures.Add(nodeEventHarness.Server.Requests.Count + 1);

            Assert.Equal(ids.Take(2), (await nodeEventFeed.UpdateAsync(serial, false)).Select(x => x.Id));
            Assert.False(nodeEventFeed.IsRead);
            Assert.Equal(2, nodeEventFeed.NodeEvents()!.Count);
            Assert.True(nodeEventFeed.IsBehind(serial));

            Assert.Equal(ids.Skip(2), (await nodeEventFeed.UpdateAsync(serial, false)).Select(x => x.Id));
            Assert.True(nodeEventFeed.IsRead);
            Assert.Equal(5, nodeEventFeed.NodeEvents()!.Count);
        }

        /// <summary>
        /// A failed first read leaves the events unknown, never empty; what was history then stays history and what came after it is told once the read works. A later failed read keeps the list.
        /// </summary>
        [Fact]
        public async Task NodeEventFeed_AFailedReadIsUnknown()
        {
            using NodeEventHarness nodeEventHarness = new();
            NodeEvent nodeEvent_History = nodeEventHarness.Add(TimeSpan.FromHours(-1), NodeEventSeverity.Security);
            NodeEventFeed nodeEventFeed = nodeEventHarness.Feed();
            nodeEventHarness.Server.IsDown = true;

            Assert.Empty(await nodeEventFeed.UpdateAsync(Serial(nodeEvent_History), false));
            Assert.False(nodeEventFeed.IsRead);
            Assert.Null(nodeEventFeed.NodeEvents());
            Assert.Null(nodeEventFeed.Cursor);

            NodeEvent nodeEvent_Missed = nodeEventHarness.Add(TimeSpan.FromMinutes(1), NodeEventSeverity.Decision);
            nodeEventHarness.Clock.UtcNow += TimeSpan.FromMinutes(2);
            nodeEventHarness.Server.IsDown = false;

            // The tray restarted meanwhile: the history it may not tell is in the file.
            NodeEventFeed nodeEventFeed_Restarted = nodeEventHarness.Feed();
            Assert.Null(nodeEventFeed_Restarted.NodeEvents());
            Assert.Equal(nodeEvent_Missed.Id, Assert.Single(await nodeEventFeed_Restarted.UpdateAsync(Serial(nodeEvent_Missed), false)).Id);
            Assert.Equal(2, nodeEventFeed_Restarted.NodeEvents()!.Count);

            nodeEventHarness.Server.IsDown = true;
            Assert.Empty(await nodeEventFeed_Restarted.UpdateAsync(Serial(nodeEvent_Missed) + 1, false));
            Assert.False(nodeEventFeed_Restarted.IsRead);
            Assert.Equal(2, nodeEventFeed_Restarted.NodeEvents()!.Count);
        }

        /// <summary>
        /// The events are kept 30 days: a restart shows them without asking, older ones leave the list and the file, another pairing starts again and a damaged file is read as nothing.
        /// </summary>
        [Fact]
        public async Task NodeEventFeed_KeepsThirtyDaysAcrossRestarts()
        {
            using NodeEventHarness nodeEventHarness = new();
            NodeEventFeed nodeEventFeed = nodeEventHarness.Feed();
            await nodeEventFeed.UpdateAsync(0, false);
            NodeEvent nodeEvent = nodeEventHarness.Add(TimeSpan.FromMinutes(1), NodeEventSeverity.Security, "Kept for a month.");
            nodeEventHarness.Clock.UtcNow += TimeSpan.FromMinutes(2);
            await nodeEventFeed.UpdateAsync(Serial(nodeEvent), false);

            int requests = nodeEventHarness.Server.Requests.Count;
            NodeEventFeed nodeEventFeed_Restarted = nodeEventHarness.Feed();
            Assert.Equal("Kept for a month.", Assert.Single(nodeEventFeed_Restarted.NodeEvents()!).Text);
            Assert.False(nodeEventFeed_Restarted.IsBehind(Serial(nodeEvent)));
            Assert.Empty(await nodeEventFeed_Restarted.UpdateAsync(Serial(nodeEvent), false));
            Assert.Equal(requests, nodeEventHarness.Server.Requests.Count);

            // The event was written a minute before now.
            nodeEventHarness.Clock.UtcNow += TimeSpan.FromDays(30) - TimeSpan.FromMinutes(2);
            Assert.Single(nodeEventFeed_Restarted.NodeEvents()!);
            nodeEventHarness.Clock.UtcNow += TimeSpan.FromMinutes(2);
            Assert.Empty(nodeEventFeed_Restarted.NodeEvents()!);

            NodeEvent nodeEvent_Later = nodeEventHarness.Add(TimeSpan.Zero);
            await nodeEventFeed_Restarted.UpdateAsync(Serial(nodeEvent_Later), false);
            Assert.DoesNotContain(nodeEvent.Id.ToString("D"), File.ReadAllText(nodeEventHarness.EventsPath));
            Assert.Contains(nodeEvent_Later.Id.ToString("D"), File.ReadAllText(nodeEventHarness.EventsPath));

            NodeEventFeed nodeEventFeed_Other = nodeEventHarness.Feed(Guid.NewGuid());
            Assert.Null(nodeEventFeed_Other.NodeEvents());
            Assert.Empty(await nodeEventFeed_Other.UpdateAsync(Serial(nodeEvent_Later), false));

            File.WriteAllText(nodeEventHarness.EventsPath, "{ \"NodeId\": ");
            NodeEventFeed nodeEventFeed_Damaged = nodeEventHarness.Feed();
            Assert.Null(nodeEventFeed_Damaged.NodeEvents());
            Assert.Empty(await nodeEventFeed_Damaged.UpdateAsync(Serial(nodeEvent_Later), false));
            Assert.Single(nodeEventFeed_Damaged.NodeEvents()!);
        }

        /// <summary>
        /// "Quiet while I work" tells only decisions and security events; the list keeps every event.
        /// </summary>
        [Fact]
        public async Task NodeEventFeed_QuietWhileWorkingTellsDecisionsAndSecurityOnly()
        {
            using NodeEventHarness nodeEventHarness = new();
            NodeEventFeed nodeEventFeed = nodeEventHarness.Feed();
            await nodeEventFeed.UpdateAsync(0, true);

            NodeEventSeverity[] nodeEventSeverities = [NodeEventSeverity.Info, NodeEventSeverity.Notice, NodeEventSeverity.Warning, NodeEventSeverity.Security, NodeEventSeverity.Decision];
            for (int i = 0; i < nodeEventSeverities.Length; i++)
            {
                nodeEventHarness.Add(TimeSpan.FromMinutes(i + 1), nodeEventSeverities[i]);
            }

            nodeEventHarness.Clock.UtcNow += TimeSpan.FromMinutes(10);

            List<NodeEvent> nodeEvents = await nodeEventFeed.UpdateAsync(Serial(nodeEventHarness.Server.NodeEvents[^1]), true);

            Assert.Equal([NodeEventSeverity.Security, NodeEventSeverity.Decision], nodeEvents.Select(x => x.Severity));
            Assert.Equal(5, nodeEventFeed.NodeEvents()!.Count);
        }

        /// <summary>
        /// Which severities are toasted, with and without "Quiet while I work".
        /// </summary>
        /// <param name="nodeEventSeverity">The severity of the event.</param>
        /// <param name="toasted">Whether it is toasted normally.</param>
        /// <param name="toastedQuiet">Whether it is toasted while the user works quietly.</param>
        [Theory]
        [InlineData(NodeEventSeverity.Undefined, false, false)]
        [InlineData(NodeEventSeverity.Info, false, false)]
        [InlineData(NodeEventSeverity.Notice, true, false)]
        [InlineData(NodeEventSeverity.Warning, true, false)]
        [InlineData(NodeEventSeverity.Security, true, true)]
        [InlineData(NodeEventSeverity.Decision, true, true)]
        public void NodeEventFeed_IsToast(NodeEventSeverity nodeEventSeverity, bool toasted, bool toastedQuiet)
        {
            NodeEvent nodeEvent = EventAt(DateTimeOffset.UtcNow, nodeEventSeverity);

            Assert.Equal(toasted, DiGi.Node.UI.Query.IsToast(nodeEvent, false));
            Assert.Equal(toastedQuiet, DiGi.Node.UI.Query.IsToast(nodeEvent, true));
        }

        /// <summary>
        /// The content of events.json survives the serialization check and a copy.
        /// </summary>
        [Fact]
        public void NodeEventFeed_DataRoundTrip()
        {
            NodeEvent nodeEvent = EventAt(new DateTimeOffset(2026, 12, 22, 9, 14, 0, TimeSpan.Zero), NodeEventSeverity.Decision, "A <name> & \"more\".");
            NodeEventData nodeEventData = new(Guid.NewGuid(), 42, 41, [nodeEvent]);

            DiGi.Core.xUnit.Query.SerializationCheck(nodeEventData);

            NodeEventData nodeEventData_Copy = new(nodeEventData);
            Assert.Equal(nodeEventData.NodeId, nodeEventData_Copy.NodeId);
            Assert.Equal(42, nodeEventData_Copy.Cursor);
            Assert.Equal(41, nodeEventData_Copy.HistorySerial);
            Assert.Equal(nodeEvent.Text, Assert.Single(nodeEventData_Copy.NodeEvents!).Text);
        }
    }
}
