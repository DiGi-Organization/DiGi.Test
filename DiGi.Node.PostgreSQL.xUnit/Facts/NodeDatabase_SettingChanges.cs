using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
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
        /// Verifies that the account is told of a change of its own values with a Notice (24 §7 rule 5): the user's own value, a shorter retention of it, and not a change of the platform or one that changes nothing; and that a looser limit is refused without a trace.
        /// </summary>
        [MediumSkippableFact]
        public async Task Setting_UserChange_TellsTheAccount()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();

            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("notify.longJobMinutes", NodeSettingSource.User, nodeUser, 45, null)).Outcome);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.SettingChanged));
            Assert.Equal($"{(int)NodeEventSeverity.Notice},{(int)NodeEventActor.User},{nodeUser.UserId}", await ScalarAsync(npgsqlConnection, $"SELECT severity::text || ',' || actor::text || ',' || recipient_user_id::text FROM {TableName.Event} WHERE type = {(int)NodeEventType.SettingChanged}"));
            Assert.Contains("\"oldValue\":30", (await ScalarAsync(npgsqlConnection, $"SELECT data::text FROM {TableName.Event} WHERE type = {(int)NodeEventType.SettingChanged}"))!.Replace(" ", string.Empty));

            // The same value again changes nothing, so it tells nothing.
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("notify.longJobMinutes", NodeSettingSource.User, nodeUser, 45, null)).Outcome);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.SettingChanged));

            // A shorter retention waits, and the account gets the notice of that kind.
            Assert.Equal(NodeSettingChangeOutcome.Delayed, (await npgsqlConnection.SetNodeSettingAsync("retention.outputDays", NodeSettingSource.User, nodeUser, 60, null)).Outcome);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.RetentionShortened));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.SettingChanged));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Event, $"type = {(int)NodeEventType.RetentionShortened} AND recipient_user_id = {nodeUser.UserId} AND actor = {(int)NodeEventActor.User}"));

            // A value for everybody that is not a shorter retention sends nothing, and a looser limit is refused.
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxPerHour", NodeSettingSource.Platform, null, 100, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.NotAllowed, (await npgsqlConnection.SetNodeSettingAsync("retention.outputDays", NodeSettingSource.User, nodeUser, 120, null)).Outcome);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.SettingChanged));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.RetentionShortened));
        }

        /// <summary>
        /// Verifies that the use of the counted limits is the account's own: its machines, its queued and running jobs and the jobs of the last hour, and nothing of another account.
        /// </summary>
        [MediumSkippableFact]
        public async Task Setting_Usages_CountTheAccountOnly()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);

            Guid nodeId = await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            await InsertTestNodeAsync(npgsqlConnection, nodeUser_Other);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid jobId_Old = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Other, packageId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '2 hours' WHERE id = '{jobId_Old}'");

            List<NodeSettingUsage> nodeSettingUsages = (await npgsqlConnection.NodeSettingUsagesAsync(nodeUser.UserId))!;
            Assert.Equal(["nodes.maxPerAccount=2", "jobs.maxActive=2", "jobs.maxPerHour=1"], nodeSettingUsages.Select(x => $"{x.Key}={x.Value}"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = {(int)NodeJobStatus.Succeeded} WHERE id = '{jobId_Old}'");
            Assert.Equal(1, (await npgsqlConnection.NodeSettingUsagesAsync(nodeUser.UserId))!.First(x => x.Key == "jobs.maxActive").Value);

            Assert.Equal(["nodes.maxPerAccount=0", "jobs.maxActive=0", "jobs.maxPerHour=0"], (await npgsqlConnection.NodeSettingUsagesAsync(nodeUser_Other.UserId + 1000))!.Select(x => $"{x.Key}={x.Value}"));
            Assert.Null(await ((NpgsqlConnection?)null).NodeSettingUsagesAsync(nodeUser.UserId));
        }

        /// <summary>
        /// Verifies that a lowered limit stops and deletes nothing (24 §7 rule 1): an account above the new machine limit keeps its machines and its pairing is refused, and a lowered job limit keeps the running jobs and refuses the next one.
        /// </summary>
        [MediumSkippableFact]
        public async Task Setting_LoweredLimit_RemovesNothing()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);

            Guid nodeId = await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            await InsertTestNodeAsync(npgsqlConnection, nodeUser);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("nodes.maxPerAccount", NodeSettingSource.Account, nodeUser, 1, "fact")).Outcome);

            // The workflows of the account are held to its jobs, so they go down first (24 §7 rule 3).
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("workflows.maxRunning", NodeSettingSource.Account, nodeUser, 1, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Account, nodeUser, 1, "fact")).Outcome);

            Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.Node, $"revoked_at IS NULL"));
            Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.Job, $"user_id = {nodeUser.UserId} AND status = {(int)NodeJobStatus.Queued}"));

            DiGi.Node.Classes.Node node = TestNode(nodeUser);
            Assert.Equal(NodeInsertOutcome.LimitReached, await npgsqlConnection.InsertNodeAsync(node, node.Id.ToString("N")));
            Assert.Equal(NodeInsertOutcome.LimitReached, (await npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId), NodeJobCreator.User, null, null)).Outcome);
            Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.Node, $"revoked_at IS NULL"));
            Assert.Equal("3", await CountAsync(npgsqlConnection, TableName.Job, $"user_id = {nodeUser.UserId}"));
        }

        /// <summary>
        /// Verifies that a limit lowered below what an account already has does not touch the job at work: it still completes.
        /// </summary>
        [MediumSkippableFact]
        public async Task Setting_LoweredLimit_RunningJobCompletes()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            (Guid nodeId, Guid jobId, Guid claimId) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            (Guid nodeId_Second, Guid jobId_Second, Guid claimId_Second) = await ClaimTestNodeJobAsync(npgsqlConnection, testUserDirectory, nodeUser);
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.StartNodeJobAsync(nodeId, jobId, claimId)).Outcome);
            Assert.Equal(NodeTransitionOutcome.Done, (await npgsqlConnection.StartNodeJobAsync(nodeId_Second, jobId_Second, claimId_Second)).Outcome);

            foreach (string key in new[] { "nodes.maxPerAccount", "workflows.maxRunning", "jobs.maxActive" })
            {
                Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync(key, NodeSettingSource.Account, nodeUser, 1, "fact")).Outcome);
            }

            Assert.Equal(NodeTransitionOutcome.Done, (await CompleteAsync(npgsqlConnection, nodeId, jobId, claimId)).Outcome);
            Assert.Equal(NodeTransitionOutcome.Done, (await CompleteAsync(npgsqlConnection, nodeId_Second, jobId_Second, claimId_Second)).Outcome);
        }
    }
}
