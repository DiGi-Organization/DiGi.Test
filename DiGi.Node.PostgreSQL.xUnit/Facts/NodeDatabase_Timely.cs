using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the rule for old script versions (D102): disabled 30 days after a newer one of the same solver version was published, never the newest one, never a user's own, and at once for another solver version; the sweep then cancels the waiting job and leaves the running one.
        /// </summary>
        [MediumSkippableFact]
        public async Task Timely_OldPackageVersions()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();

            Guid packageId_Old = await InsertVersionAsync("a.step", "1.0.0", null);
            Guid packageId_New = await InsertVersionAsync("a.step", "2.0.0", null);
            Guid packageId_Alone = await InsertVersionAsync("b.step", "1.0.0", null);
            Guid packageId_User = await InsertVersionAsync("c.step", "1.0.0", null, nodeUser);
            Guid packageId_User_New = await InsertVersionAsync("c.step", "2.0.0", null, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET created_at = now() - interval '100 days' WHERE id IN ('{packageId_Old}', '{packageId_Alone}', '{packageId_User}');");
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET created_at = now() - interval '29 days' WHERE id IN ('{packageId_New}', '{packageId_User_New}');");

            Assert.Equal(0, await npgsqlConnection.DisableOutdatedNodePackagesAsync(null));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET created_at = now() - interval '31 days' WHERE id IN ('{packageId_New}', '{packageId_User_New}');");
            Assert.Equal(1, await npgsqlConnection.DisableOutdatedNodePackagesAsync(null));
            Assert.Equal(packageId_Old.ToString(), await ScalarAsync(npgsqlConnection, $"SELECT id FROM {TableName.Package} WHERE disabled_at IS NOT NULL"));

            // Another solver version than the server's: disabled at once, a package no server step checks is not.
            Guid packageId_Solver = await InsertVersionAsync("d.step", "1.0.0", 1);
            Guid jobId_Waiting = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId_Solver);
            Guid jobId_Running = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId_Solver);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 3, claimed_at = now() WHERE id = '{jobId_Running}';");

            Assert.Equal(0, await npgsqlConnection.DisableOutdatedNodePackagesAsync(1));
            Assert.Equal(1, await npgsqlConnection.DisableOutdatedNodePackagesAsync(2));
            await npgsqlConnection.SweepNodeJobsAsync(null, null);

            Assert.Equal("12,21", await JobAsync(npgsqlConnection, jobId_Waiting, "status, reason"));
            Assert.Equal("3,0", await JobAsync(npgsqlConnection, jobId_Running, "status, reason"));

            async Task<Guid> InsertVersionAsync(string name, string version, int? solverVersion, NodeUser? nodeUser_Owner = null)
            {
                PackageManifest packageManifest = TestPackageManifest(name, nodeUser_Owner is null ? PackageTrust.System : PackageTrust.User);
                PackageManifest packageManifest_Version = new(packageManifest.Name, version, packageManifest.Trust, packageManifest.Kind, packageManifest.RuntimeApi, packageManifest.TargetFramework, packageManifest.Frameworks, packageManifest.EntryPoint, packageManifest.Capabilities, packageManifest.Sandbox, packageManifest.ParametersJson, packageManifest.Files, packageManifest.Execution, packageManifest.Requirements, packageManifest.Resources, packageManifest.Limits, solverVersion);

                return await InsertTestPackageAsync(npgsqlConnection, packageManifest_Version, nodeUser_Owner);
            }
        }

        /// <summary>
        /// Verifies the events only time causes for a machine (17 §7.2): one for a machine that went offline holding jobs, one after 24 hours, one when it is back and one before it is disconnected as unused, each once per silence.
        /// </summary>
        [MediumSkippableFact]
        public async Task Timely_MachineEvents()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, _) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            (_, Guid jobId_Second, _) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET claimed_node_id = '{nodeId}' WHERE id = '{jobId_Second}';");
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 5, interrupted_at = now() WHERE id IN ('{jobId}', '{jobId_Second}');");
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET last_seen_at = now();");

            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            Assert.Equal("0", await EventCountAsync(npgsqlConnection, NodeEventType.NodeOfflineWithJob));

            // One event for the machine, not one for each of its two jobs, and none again in the same silence.
            await SeenAsync("5 minutes");
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.NodeOfflineWithJob));

            // A silence that began after the event is a new one, unless the event is less than ten minutes old.
            await SeenAsync("3 minutes");
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Event} SET created_at = now() - interval '5 minutes';");
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.NodeOfflineWithJob));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Event} SET created_at = now() - interval '1 hour';");
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            Assert.Equal("2", await EventCountAsync(npgsqlConnection, NodeEventType.NodeOfflineWithJob));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 12;");
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Event};");

            await SeenAsync("25 hours");
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"type = {(int)NodeEventType.NodeOffline} AND node_id = '{nodeId}'"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Event} SET created_at = now() - interval '1 hour';");
            await SeenAsync("1 second");
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"type = {(int)NodeEventType.NodeReturned} AND node_id = '{nodeId}'"));

            await SeenAsync("84 days");
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"type = {(int)NodeEventType.NodeUnusedSoon} AND node_id = '{nodeId}'"));

            async Task SeenAsync(string ago)
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET last_seen_at = now() - interval '{ago}' WHERE id = '{nodeId}';");
            }
        }

        /// <summary>
        /// Verifies that a creator is told once, a day ahead, that a waiting job ends, and that the lock of a pass is held by one pass only.
        /// </summary>
        [MediumSkippableFact]
        public async Task Timely_WaitingAndLock()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '5 days 23 hours';");
            Assert.Equal(0, await npgsqlConnection.InsertNodeLongWaitingJobEventsAsync());
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '6 days 1 hour';");
            Assert.Equal(1, await npgsqlConnection.InsertNodeLongWaitingJobEventsAsync());
            Assert.Equal(0, await npgsqlConnection.InsertNodeLongWaitingJobEventsAsync());

            NodeWaitingJobResult nodeWaitingJobResult = Assert.Single((await npgsqlConnection.NodeWaitingJobResultsAsync())!);
            Assert.Equal(jobId, nodeWaitingJobResult.JobId);
            Assert.Equal(nodeUser.UserId, nodeWaitingJobResult.UserId);

            // Events a sender took are not handed to it again; older than a day are never handed.
            List<(NodeUser NodeUser, List<NodeEvent> NodeEvents)> pending = (await npgsqlConnection.NodePendingMailEventsAsync())!;
            Assert.Equal(nodeUser.UserId, Assert.Single(pending).NodeUser.UserId);
            Assert.Equal(1, await npgsqlConnection.SetNodeEventsEmailedAsync(pending[0].NodeEvents.Select(x => x.Id)));
            Assert.Empty((await npgsqlConnection.NodePendingMailEventsAsync())!);

            NodePostgreSQLConverter nodePostgreSQLConverter = new(RequiredNodeConnectionData());
            await using (NodeSweepLock? nodeSweepLock = await nodePostgreSQLConverter.NodeSweepLockAsync())
            {
                Assert.NotNull(nodeSweepLock);
                Assert.Null(await nodePostgreSQLConverter.NodeSweepLockAsync());
            }

            await using NodeSweepLock? nodeSweepLock_Again = await nodePostgreSQLConverter.NodeSweepLockAsync();
            Assert.NotNull(nodeSweepLock_Again);
        }

        /// <summary>
        /// Verifies that the retention clean-up deletes an operator alarm 90 days after it was over and keeps an open one.
        /// </summary>
        [MediumSkippableFact]
        public async Task Timely_AlarmHistory()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Alarm} (id, key, severity, data, over_at) VALUES (gen_random_uuid(), 'a', 3, '{{}}', now() - interval '91 days'), (gen_random_uuid(), 'b', 3, '{{}}', now() - interval '89 days'), (gen_random_uuid(), 'c', 3, '{{}}', NULL);");

            Assert.Equal(1, (await npgsqlConnection.DeleteExpiredNodeDataAsync())!.AlarmCount);
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.Alarm));
        }

        /// <summary>
        /// Verifies the machine name a member is told (15 §5): the data of a job event and of the offline-with-job event holds the display name only, never the Windows machine name, while the owner gets the display name or, without one, the machine name.
        /// </summary>
        [MediumSkippableFact]
        public async Task Timely_MemberNeverReadsTheWindowsName()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Member = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid nodeId = await InsertReadyNodeAsync(npgsqlConnection, nodeUser);
            await AddTestMemberAsync(npgsqlConnection, nodeId, nodeUser_Member);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid jobId_Member = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Member, packageId, nodeId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = 5, interrupted_at = now(), claimed_node_id = '{nodeId}';");

            foreach (string? displayName in new[] { null, "Studio" })
            {
                await ExecuteAsync(npgsqlConnection, $"DELETE FROM {TableName.Event}; UPDATE {TableName.Node} SET machine_name = 'SECRET-PC', display_name = {(displayName is null ? "NULL" : $"'{displayName}'")}, last_seen_at = now() - interval '5 minutes' WHERE id = '{nodeId}';");

                Assert.Equal(2, await npgsqlConnection.InsertNodeJobEventAsync([jobId, jobId_Member], NodeEventType.JobStarted, NodeEventSeverity.Info, NodeEventActor.Node));
                await npgsqlConnection.InsertNodeMachineTimelyEventsAsync();

                NodeEventType[] nodeEventTypes = [NodeEventType.JobStarted, NodeEventType.NodeOfflineWithJob];
                foreach (NodeEventType nodeEventType in nodeEventTypes)
                {
                    Assert.Equal(displayName ?? "SECRET-PC", await NameAsync(nodeEventType, nodeUser));
                    Assert.Equal(displayName ?? "none", await NameAsync(nodeEventType, nodeUser_Member));
                }

                Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Event, $"recipient_user_id = {nodeUser_Member.UserId} AND data::text LIKE '%SECRET-PC%'"));
            }

            async Task<string?> NameAsync(NodeEventType nodeEventType, NodeUser nodeUser_Recipient)
            {
                return await ScalarAsync(npgsqlConnection, $"SELECT COALESCE(data ->> 'machineName', 'none') FROM {TableName.Event} WHERE type = {(int)nodeEventType} AND recipient_user_id = {nodeUser_Recipient.UserId}");
            }
        }
    }
}
