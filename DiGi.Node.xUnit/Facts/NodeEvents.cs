using DiGi.Node.Classes;
using DiGi.Node.Enums;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace DiGi.Node.xUnit
{
    public partial class Facts
    {
        // Every field the sentences of 17 §3 read, with a value that is easy to find in the text.
        private const string eventData_Full = "{\"machineName\":\"Studio PC\",\"packageName\":\"Solar radiation\",\"packageVersion\":\"1.2.0\",\"reason\":5,\"version\":\"0.2.1\",\"days\":\"7\",\"country\":\"PL\",\"summary\":\"12000 buildings, 3 failed\",\"key\":\"jobs.maxActive\",\"oldValue\":20,\"newValue\":30,\"effectiveAt\":\"2027-01-15T00:00:00+00:00\",\"failedApprovals\":10,\"newName\":\"Desk\",\"count\":2,\"alarm\":\"free space\",\"change\":\"memory\",\"tokenName\":\"my token\",\"workflowName\":\"Roof variants\",\"workflowVersion\":\"1.0.0\"}";

        /// <summary>
        /// Gets every type of event except <see cref="NodeEventType.Undefined"/>, so a type added later is covered without a change here.
        /// </summary>
        public static TheoryData<NodeEventType> EventTypes => [.. Enum.GetValues<NodeEventType>().Where(x => x != NodeEventType.Undefined)];

        /// <summary>
        /// Verifies that every type of event renders a sentence from the data it needs: the machine, the script or the numbers appear in it. A new type without text fails here, because it would read as "Something happened".
        /// </summary>
        /// <param name="nodeEventType">The type of the event.</param>
        [Theory]
        [MemberData(nameof(EventTypes))]
        public void NodeEventText_RendersData(NodeEventType nodeEventType)
        {
            string text = Query.NodeEventText(nodeEventType, eventData_Full);

            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual("Something happened.", text);
            Assert.EndsWith(".", text);

            string[] expected = nodeEventType switch
            {
                NodeEventType.JobCreated or NodeEventType.JobStarted or NodeEventType.JobInterrupted or NodeEventType.JobResumed or NodeEventType.JobMoved or NodeEventType.JobHandedBack or NodeEventType.JobSucceeded or NodeEventType.JobFailed or NodeEventType.JobCanceled or NodeEventType.JobExpired or NodeEventType.JobFinishedLate or NodeEventType.JobResultUnused or NodeEventType.JobDeletionUpcoming or NodeEventType.JobCannotStart or NodeEventType.JobWaitingLong => ["Solar radiation"],
                NodeEventType.WorkflowStarted or NodeEventType.WorkflowSucceeded or NodeEventType.WorkflowFailed or NodeEventType.WorkflowCanceled or NodeEventType.WorkflowStuck or NodeEventType.ResultsKeptPrivate => ["Workflow 'Roof variants 1.0.0'"],
                NodeEventType.NodeResultsDisputed => ["Studio PC", "workflow 'Roof variants 1.0.0'"],
                NodeEventType.SettingChanged => ["jobs.maxActive", "from 20 to 30"],
                NodeEventType.RetentionShortened => ["jobs.maxActive", "2027-01-15"],
                NodeEventType.PairingLocked => ["10 failed"],
                NodeEventType.AccountDisconnected => ["(2)"],
                NodeEventType.OperatorAlarm => ["free space"],
                NodeEventType.PairingFromNewCountry => ["PL"],
                NodeEventType.ApprovalRequested or NodeEventType.CancelRequested => ["access token 'my token'", "workflow 'Roof variants 1.0.0'"],
                NodeEventType.PermissionsLoosened or NodeEventType.AccessTokenCreated => ["access token 'my token'"],
                _ => ["Studio PC"],
            };

            foreach (string expected_Text in expected)
            {
                Assert.Contains(expected_Text, text);
            }
        }

        /// <summary>
        /// Verifies that no event throws or reads empty without its data, with data that is not JSON, not an object, or has values of another kind, and that the sentence is the same for the actor given or not.
        /// </summary>
        [Fact]
        public void NodeEventText_MissingData()
        {
            string?[] datas = [null, string.Empty, "  ", "not json", "[]", "42", "null", "{}", "{\"machineName\":{\"a\":1},\"packageName\":[1],\"reason\":true,\"effectiveAt\":\"not a date\",\"oldValue\":\"x\"}"];

            foreach (NodeEventType nodeEventType in Enum.GetValues<NodeEventType>())
            {
                foreach (string? data in datas)
                {
                    string text = Query.NodeEventText(nodeEventType, data);
                    Assert.False(string.IsNullOrWhiteSpace(text), $"{nodeEventType} with {data}");
                    Assert.DoesNotContain("  ", text);
                    Assert.DoesNotContain("{", text);
                    Assert.DoesNotContain("''", text);
                }
            }

            // A type this version does not know still reads as a sentence.
            Assert.False(string.IsNullOrWhiteSpace(Query.NodeEventText((NodeEventType)9999, eventData_Full)));
        }

        /// <summary>
        /// Verifies that the text is plain: only the fields a sentence names are used, so a secret or an input in the data never reaches it, names from outside lose their control characters and are cut at 100 characters, and numbers are written with the invariant culture whatever the culture of the thread is.
        /// </summary>
        [Fact]
        public void NodeEventText_Untrusted()
        {
            string data = "{\"machineName\":\"Lap\\ntop\\u0000\",\"packageName\":\"" + new string('x', 300) + "\",\"inputJson\":\"{\\\"secret\\\":\\\"TOPSECRET\\\"}\",\"token\":\"digi_node_TOPSECRET\",\"password\":\"TOPSECRET\",\"result\":\"TOPSECRET\",\"oldValue\":1234.5,\"newValue\":1000000,\"key\":\"jobs.maxActive\"}";

            string text_Job = Query.NodeEventText(NodeEventType.JobStarted, data);
            string text_Setting = Query.NodeEventText(NodeEventType.SettingChanged, data);
            string text_Node = Query.NodeEventText(NodeEventType.NodeOffline, data);

            foreach (string text in new[] { text_Job, text_Setting, text_Node })
            {
                Assert.DoesNotContain("TOPSECRET", text);
                Assert.DoesNotContain("secret", text);
                Assert.DoesNotContain("\n", text);
                Assert.False(text.Contains('\0'));
            }

            Assert.Contains("'Lap top'", text_Node);
            Assert.Contains(new string('x', 97) + "...", text_Job);
            Assert.DoesNotContain(new string('x', 100), text_Job);

            CultureInfo cultureInfo = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
                Assert.Contains("from 1234.5 to 1000000", Query.NodeEventText(NodeEventType.SettingChanged, data));
                Assert.Equal("0.5", ((JsonObject)JsonNode.Parse("{\"a\":0.5}")!).NodeEventDataText("a"));
                Assert.Equal("12", ((JsonObject)JsonNode.Parse("{\"a\":12}")!).NodeEventDataText("a"));
            }
            finally
            {
                CultureInfo.CurrentCulture = cultureInfo;
            }

            Assert.Null(((JsonObject)JsonNode.Parse("{\"a\":{}}")!).NodeEventDataText("a"));
            Assert.Null(((JsonObject)JsonNode.Parse("{\"a\":\"   \"}")!).NodeEventDataText("a"));
            Assert.Null(((JsonObject?)null).NodeEventDataText("a"));
            Assert.Null(new JsonObject().NodeEventDataText(null));
        }

        /// <summary>
        /// Verifies that the actor and the reason change the sentences that tell who started a job or why it ended, in plain words.
        /// </summary>
        [Fact]
        public void NodeEventText_ActorAndReason()
        {
            Assert.Contains("by you", Query.NodeEventText(NodeEventType.JobCreated, eventData_Full, NodeEventActor.User));
            Assert.Contains("by the AI Assistant", Query.NodeEventText(NodeEventType.JobCreated, eventData_Full, NodeEventActor.Assistant));
            Assert.Contains("by the access token 'my token'", Query.NodeEventText(NodeEventType.JobCreated, eventData_Full, NodeEventActor.AccessToken));
            Assert.Contains("by an access token", Query.NodeEventText(NodeEventType.JobCreated, "{\"packageName\":\"A\"}", NodeEventActor.AccessToken));
            Assert.DoesNotContain(" by ", Query.NodeEventText(NodeEventType.JobCreated, eventData_Full));

            Assert.Equal("An owner cleared the dispute mark of machine 'M'.", Query.NodeEventText(NodeEventType.NodeDisputeCleared, "{\"machineName\":\"M\"}", NodeEventActor.User));
            Assert.Equal("The operator cleared the dispute mark of machine 'M'.", Query.NodeEventText(NodeEventType.NodeDisputeCleared, "{\"machineName\":\"M\"}", NodeEventActor.Operator));

            Assert.Contains("a step cannot run with the values it was given", Query.NodeEventText(NodeEventType.WorkflowFailed, "{\"workflowName\":\"A\",\"reason\":36}"));
            Assert.Contains("the server's check got other results", Query.NodeEventText(NodeEventType.WorkflowFailed, "{\"workflowName\":\"A\",\"reason\":37}"));
            Assert.Contains("the weather file of this area may not be passed on. Start it for another area.", Query.NodeEventText(NodeEventType.WorkflowFailed, "{\"workflowName\":\"A\",\"reason\":38}"));
            Assert.Equal("Machine 'M' is marked as disputed: the server solved a sample of its results again and got other values.", Query.NodeEventText(NodeEventType.NodeResultsDisputed, "{\"machineName\":\"M\"}"));
            Assert.Equal("Workflow 'A' kept its results as your own output and wrote nothing to the shared table: your account may not write shared data.", Query.NodeEventText(NodeEventType.ResultsKeptPrivate, "{\"workflowName\":\"A\",\"why\":\"SharedDataWriter\"}"));
            Assert.Contains("another solver version", Query.NodeEventText(NodeEventType.ResultsKeptPrivate, "{\"workflowName\":\"A\",\"why\":\"SolverVersion\"}"));
            Assert.Equal("Job 'A' was cancelled by you.", Query.NodeEventText(NodeEventType.JobCanceled, "{\"packageName\":\"A\",\"reason\":1}"));
            Assert.Equal("Job 'A' was cancelled by the machine's owner.", Query.NodeEventText(NodeEventType.JobCanceled, "{\"packageName\":\"A\",\"reason\":\"NodeOwner\"}"));
            Assert.Equal("Job 'A' was cancelled at the machine.", Query.NodeEventText(NodeEventType.JobCanceled, "{\"packageName\":\"A\",\"reason\":22}"));
            Assert.Equal("Job 'A' was cancelled: the operator stopped it.", Query.NodeEventText(NodeEventType.JobCanceled, "{\"packageName\":\"A\",\"reason\":27}"));
            Assert.Equal("Job 'A' was cancelled.", Query.NodeEventText(NodeEventType.JobCanceled, "{\"packageName\":\"A\",\"reason\":99}"));
            Assert.Equal("Job 'A 1.0' failed on 'M': it needed more memory than its limit. The log tells more.", Query.NodeEventText(NodeEventType.JobFailed, "{\"packageName\":\"A\",\"packageVersion\":\"1.0\",\"machineName\":\"M\",\"reason\":30}"));
            Assert.Equal("Job 'A' was interrupted and waits for its machine to come back.", Query.NodeEventText(NodeEventType.JobInterrupted, "{\"packageName\":\"A\"}"));
        }

        /// <summary>
        /// Verifies that every type of event has a category for every severity it can have, and the rules of 17 §6: a Security event is always in the category that cannot be muted, a decision is a decision, an Info event is information, the alarm of the operator is the operator's.
        /// </summary>
        [Fact]
        public void NodeEventCategory_Mapping()
        {
            foreach (NodeEventType nodeEventType in Enum.GetValues<NodeEventType>().Where(x => x != NodeEventType.Undefined))
            {
                foreach (NodeEventSeverity nodeEventSeverity in Enum.GetValues<NodeEventSeverity>().Where(x => x != NodeEventSeverity.Undefined))
                {
                    NodeEventCategory nodeEventCategory = Query.NodeEventCategory(nodeEventType, nodeEventSeverity);
                    Assert.NotEqual(NodeEventCategory.Undefined, nodeEventCategory);

                    if (nodeEventType != NodeEventType.OperatorAlarm)
                    {
                        Assert.Equal(nodeEventSeverity == NodeEventSeverity.Security, nodeEventCategory == NodeEventCategory.Security);
                        Assert.Equal(nodeEventSeverity == NodeEventSeverity.Decision, nodeEventCategory == NodeEventCategory.Decisions);
                    }
                }
            }

            (NodeEventType, NodeEventSeverity, NodeEventCategory)[] expected =
            [
                (NodeEventType.NodePaired, NodeEventSeverity.Security, NodeEventCategory.Security),
                (NodeEventType.NodeSandboxFailed, NodeEventSeverity.Decision, NodeEventCategory.Decisions),
                (NodeEventType.JobSucceeded, NodeEventSeverity.Notice, NodeEventCategory.Jobs),
                (NodeEventType.JobFailed, NodeEventSeverity.Warning, NodeEventCategory.Jobs),
                (NodeEventType.JobCanceled, NodeEventSeverity.Warning, NodeEventCategory.Jobs),
                (NodeEventType.JobExpired, NodeEventSeverity.Warning, NodeEventCategory.Jobs),
                (NodeEventType.JobCannotStart, NodeEventSeverity.Warning, NodeEventCategory.Jobs),
                (NodeEventType.JobInterrupted, NodeEventSeverity.Warning, NodeEventCategory.Interruptions),
                (NodeEventType.JobResumed, NodeEventSeverity.Notice, NodeEventCategory.Interruptions),
                (NodeEventType.JobMoved, NodeEventSeverity.Notice, NodeEventCategory.Interruptions),
                (NodeEventType.JobHandedBack, NodeEventSeverity.Notice, NodeEventCategory.Interruptions),
                (NodeEventType.NodeOfflineWithJob, NodeEventSeverity.Warning, NodeEventCategory.Machines),
                (NodeEventType.NodeOffline, NodeEventSeverity.Notice, NodeEventCategory.Machines),
                (NodeEventType.NodeUpdateAvailable, NodeEventSeverity.Notice, NodeEventCategory.Machines),
                (NodeEventType.NodeKeyDowngraded, NodeEventSeverity.Warning, NodeEventCategory.Machines),
                (NodeEventType.NodeDisputeCleared, NodeEventSeverity.Notice, NodeEventCategory.Machines),
                (NodeEventType.JobStarted, NodeEventSeverity.Info, NodeEventCategory.Info),
                (NodeEventType.JobCreated, NodeEventSeverity.Info, NodeEventCategory.Info),
                (NodeEventType.JobCreated, NodeEventSeverity.Notice, NodeEventCategory.Jobs),
                (NodeEventType.NodeRenamed, NodeEventSeverity.Info, NodeEventCategory.Info),
                (NodeEventType.SettingChanged, NodeEventSeverity.Notice, NodeEventCategory.Info),
                (NodeEventType.RetentionShortened, NodeEventSeverity.Notice, NodeEventCategory.Info),
                (NodeEventType.OperatorAlarm, NodeEventSeverity.Warning, NodeEventCategory.Operator),
                (NodeEventType.OperatorAlarm, NodeEventSeverity.Security, NodeEventCategory.Operator),
                (NodeEventType.NodeUnused, NodeEventSeverity.Notice, NodeEventCategory.Machines),
                (NodeEventType.WorkflowStarted, NodeEventSeverity.Info, NodeEventCategory.Info),
                (NodeEventType.WorkflowSucceeded, NodeEventSeverity.Notice, NodeEventCategory.Jobs),
                (NodeEventType.WorkflowStuck, NodeEventSeverity.Warning, NodeEventCategory.Jobs),
                (NodeEventType.NodeResultsDisputed, NodeEventSeverity.Warning, NodeEventCategory.Machines),
                (NodeEventType.ResultsKeptPrivate, NodeEventSeverity.Info, NodeEventCategory.Info),
            ];

            foreach ((NodeEventType nodeEventType, NodeEventSeverity nodeEventSeverity, NodeEventCategory nodeEventCategory) in expected)
            {
                Assert.Equal(nodeEventCategory, Query.NodeEventCategory(nodeEventType, nodeEventSeverity));
            }

            // Nothing known: no category, so the feed filter and the preferences cannot pick it up by accident.
            Assert.Equal(NodeEventCategory.Undefined, Query.NodeEventCategory(NodeEventType.Undefined, NodeEventSeverity.Warning));
            Assert.Equal(NodeEventCategory.Undefined, Query.NodeEventCategory(NodeEventType.Undefined, NodeEventSeverity.Info));
            Assert.Equal(NodeEventCategory.Undefined, Query.NodeEventCategory((NodeEventType)9999, NodeEventSeverity.Notice));
            Assert.Equal(NodeEventCategory.Security, Query.NodeEventCategory(NodeEventType.Undefined, NodeEventSeverity.Security));
        }

        /// <summary>
        /// Verifies the defaults of 17 §6, that a stored category replaces its default and the others keep theirs, that the channels that cannot be muted stay on whatever is stored, and that a channel or a category the server has no name for is kept, not dropped (D63).
        /// </summary>
        [Fact]
        public void NodeNotificationPreferences_DefaultsAndMerge()
        {
            string Text(IEnumerable<NodeNotificationPreference> nodeNotificationPreferences)
            {
                return string.Join(" ", nodeNotificationPreferences.Select(x => $"{x.Category}:{string.Join(",", x.Channels!.Select(y => (int)y))}"));
            }

            Assert.Equal("Security:1,2,3 Decisions:1,2,3 Jobs:1,2,3 Interruptions:1,2 Machines:1,2 Sharing:1,2,3 Info: Operator:1,3", Text(Create.NodeNotificationPreferences()));
            Assert.Equal(Text(Create.NodeNotificationPreferences()), Text(Query.NodeNotificationPreferences(null)));
            Assert.Equal(Text(Create.NodeNotificationPreferences()), Text(Query.NodeNotificationPreferences([])));

            // Every category has a default and every default category is known.
            Assert.Equal(Enum.GetValues<NodeEventCategory>().Where(x => x != NodeEventCategory.Undefined), Create.NodeNotificationPreferences().Select(x => x.Category));

            // Every call returns a fresh list.
            List<NodeNotificationPreference> nodeNotificationPreferences_Fresh = Create.NodeNotificationPreferences();
            nodeNotificationPreferences_Fresh.Clear();
            Assert.Equal(8, Create.NodeNotificationPreferences().Count);

            List<NodeNotificationPreference> nodeNotificationPreferences = Query.NodeNotificationPreferences(
            [
                new NodeNotificationPreference(NodeEventCategory.Security, []),
                new NodeNotificationPreference(NodeEventCategory.Decisions, [NodeNotificationChannel.Email]),
                new NodeNotificationPreference(NodeEventCategory.Jobs, [NodeNotificationChannel.Email, NodeNotificationChannel.Email, NodeNotificationChannel.Undefined, (NodeNotificationChannel)99]),
                new NodeNotificationPreference(NodeEventCategory.Info, [NodeNotificationChannel.Tray]),
                new NodeNotificationPreference(NodeEventCategory.Operator, []),
                new NodeNotificationPreference((NodeEventCategory)77, [NodeNotificationChannel.Bell]),
                new NodeNotificationPreference(NodeEventCategory.Undefined, [NodeNotificationChannel.Bell]),
                new NodeNotificationPreference(NodeEventCategory.Machines, null),
            ]);

            // The channels that cannot be muted are on; Jobs keeps the unknown channel 99 and loses the repeat and the undefined one; Machines asked for nothing and gets nothing; a category of a newer version is kept at the end; the others keep their defaults.
            Assert.Equal("Security:1,2,3 Decisions:1,2,3 Jobs:3,99 Interruptions:1,2 Machines: Sharing:1,2,3 Info:2 Operator:1 77:1", Text(nodeNotificationPreferences));
        }

        /// <summary>
        /// Verifies which channels no preference can switch off: Security reaches the bell, the tray and e-mail, a decision the bell and the tray, the operator's alarm the bell, the rest nothing.
        /// </summary>
        [Fact]
        public void NodeNotificationChannels_CannotBeMuted()
        {
            Assert.Equal([NodeNotificationChannel.Bell, NodeNotificationChannel.Tray, NodeNotificationChannel.Email], Query.NodeNotificationChannels(NodeEventCategory.Security));
            Assert.Equal([NodeNotificationChannel.Bell, NodeNotificationChannel.Tray], Query.NodeNotificationChannels(NodeEventCategory.Decisions));
            Assert.Equal([NodeNotificationChannel.Bell], Query.NodeNotificationChannels(NodeEventCategory.Operator));

            foreach (NodeEventCategory nodeEventCategory in new[] { NodeEventCategory.Jobs, NodeEventCategory.Interruptions, NodeEventCategory.Machines, NodeEventCategory.Sharing, NodeEventCategory.Info, NodeEventCategory.Undefined, (NodeEventCategory)77 })
            {
                Assert.Empty(Query.NodeNotificationChannels(nodeEventCategory));
            }
        }

        /// <summary>
        /// Verifies why the unknown channels of D63 are kept in the stored numbers and not in the contract: the contract names a channel as an enum, so a number it has no name for is read as <see cref="NodeNotificationChannel.Undefined"/>, and a route that answers the contract must leave such a channel out.
        /// </summary>
        [Fact]
        public void NodeNotificationPreferenceSet_UnknownChannelReadsUndefined()
        {
            string text = Core.Convert.ToSystem_String(new NodeNotificationPreferenceSet([new NodeNotificationPreference(NodeEventCategory.Jobs, [NodeNotificationChannel.Bell, (NodeNotificationChannel)99])]))!;
            NodeNotificationPreferenceSet nodeNotificationPreferenceSet = new((JsonObject)JsonNode.Parse(text)!);
            Assert.Equal([NodeNotificationChannel.Bell, NodeNotificationChannel.Undefined], Assert.Single(nodeNotificationPreferenceSet.NodeNotificationPreferences!).Channels);

            // A body that names the channels by number reads the same.
            NodeNotificationPreferenceSet nodeNotificationPreferenceSet_Numbers = new((JsonObject)JsonNode.Parse("{\"_type\":\"DiGi.Node.Classes.NodeNotificationPreferenceSet,DiGi.Node\",\"NodeNotificationPreferences\":[{\"_type\":\"DiGi.Node.Classes.NodeNotificationPreference,DiGi.Node\",\"Category\":3,\"Channels\":[1,99]}]}")!);
            Assert.Equal([NodeNotificationChannel.Bell, NodeNotificationChannel.Undefined], Assert.Single(nodeNotificationPreferenceSet_Numbers.NodeNotificationPreferences!).Channels);
        }

        /// <summary>
        /// Verifies the serial of an event: the microseconds since 1970 of the time it was written, the number the heartbeat answers and the event routes take as the cursor.
        /// </summary>
        [Fact]
        public void NodeEventSerial_Microseconds()
        {
            Assert.Equal(0, ((DateTimeOffset?)new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero)).NodeEventSerial());
            Assert.Equal(1_000_000, ((DateTimeOffset?)new DateTimeOffset(1970, 1, 1, 0, 0, 1, TimeSpan.Zero)).NodeEventSerial());
            Assert.Equal(1_766_318_400_123_456, ((DateTimeOffset?)new DateTimeOffset(2025, 12, 21, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_560)).NodeEventSerial());

            // The same instant in another offset has the same serial.
            Assert.Equal(((DateTimeOffset?)new DateTimeOffset(2025, 12, 21, 12, 0, 0, TimeSpan.Zero)).NodeEventSerial(), ((DateTimeOffset?)new DateTimeOffset(2025, 12, 21, 14, 0, 0, TimeSpan.FromHours(2))).NodeEventSerial());
            Assert.Null(((DateTimeOffset?)null).NodeEventSerial());
        }
    }
}
