using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies the defaults, the order of the three levels and that a user can only tighten a limit.
        /// </summary>
        [MediumSkippableFact]
        public async Task Setting_Levels()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();

            async Task<NodeSettingResult> ResultAsync(string key, int? userId)
            {
                return (await npgsqlConnection.NodeSettingResultsAsync(userId))!.First(x => x.Key == key);
            }

            Assert.Equal(20, (await ResultAsync("jobs.maxActive", nodeUser.UserId)).Value);

            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Platform, null, 30, "fact")).Outcome);
            Assert.Equal(30, (await ResultAsync("jobs.maxActive", nodeUser.UserId)).Value);
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Account, nodeUser, 50, "fact")).Outcome);
            Assert.Equal(50, (await ResultAsync("jobs.maxActive", nodeUser.UserId)).Value);
            Assert.Equal(30, (await ResultAsync("jobs.maxActive", null)).Value);
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.SettingChanged));

            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.ResetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Account, nodeUser, "fact")).Outcome);
            Assert.Equal(30, (await ResultAsync("jobs.maxActive", nodeUser.UserId)).Value);

            Assert.Equal(NodeSettingChangeOutcome.NotAllowed, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.User, nodeUser, 5, null)).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.NotAllowed, (await npgsqlConnection.SetNodeSettingAsync("jobs.unknown", NodeSettingSource.Platform, null, 5, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.Invalid, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Platform, null, 5, null)).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.Invalid, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Account, null, 5, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.OutOfRange, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Platform, null, 201, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.NotAllowed, (await npgsqlConnection.SetNodeSettingAsync("retention.jobDays", NodeSettingSource.User, nodeUser, 120, null)).Outcome);
        }

        /// <summary>
        /// Verifies that a pair of settings that depend on each other is refused when broken at one level and takes the stricter value across levels.
        /// </summary>
        [MediumSkippableFact]
        public async Task Setting_Pairs()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();

            NodeSettingChangeResult nodeSettingChangeResult = await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Platform, null, 4, "fact");
            Assert.Equal(NodeSettingChangeOutcome.Conflict, nodeSettingChangeResult.Outcome);
            Assert.Equal(["workflows.maxRunning", "jobs.maxActive"], nodeSettingChangeResult.ConflictKeys!);

            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("workflows.maxRunning", NodeSettingSource.Account, nodeUser, 10, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Platform, null, 8, "fact")).Outcome);

            List<NodeSettingResult> nodeSettingResults = (await npgsqlConnection.NodeSettingResultsAsync(nodeUser.UserId))!;
            Assert.Equal(8, nodeSettingResults.First(x => x.Key == "workflows.maxRunning").Value);
            Assert.Equal(8, nodeSettingResults.First(x => x.Key == "jobs.maxActive").Value);
        }

        /// <summary>
        /// Verifies that a shorter retention waits seven days, can be taken back and tells the accounts, and that a longer one counts at once.
        /// </summary>
        [MediumSkippableFact]
        public async Task Setting_ShorterRetention_IsDelayed()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, await InsertTestPackageAsync(npgsqlConnection));

            async Task<long> ValueAsync()
            {
                return (await npgsqlConnection.NodeSettingResultsAsync(nodeUser.UserId))!.First(x => x.Key == "retention.jobDays").Value;
            }

            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("retention.jobDays", NodeSettingSource.Platform, null, 120, "fact")).Outcome);
            Assert.Equal(120, await ValueAsync());

            NodeSettingChangeResult nodeSettingChangeResult = await npgsqlConnection.SetNodeSettingAsync("retention.jobDays", NodeSettingSource.Platform, null, 100, "fact");
            Assert.Equal(NodeSettingChangeOutcome.Delayed, nodeSettingChangeResult.Outcome);
            Assert.NotNull(nodeSettingChangeResult.EffectiveAt);
            Assert.Equal(120, await ValueAsync());
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.RetentionShortened));

            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("retention.jobDays", NodeSettingSource.Platform, null, 120, "fact")).Outcome);
            Assert.Equal(120, await ValueAsync());

            Assert.Equal(NodeSettingChangeOutcome.Delayed, (await npgsqlConnection.ResetNodeSettingAsync("retention.jobDays", NodeSettingSource.Platform, null, "fact")).Outcome);
            Assert.Equal(120, await ValueAsync());

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Setting} SET effective_at = now() - interval '1 second';");
            Assert.Equal(90, await ValueAsync());
        }

        /// <summary>
        /// Verifies that a stored value outside its range is marked, and that missing tables answer null, not the defaults.
        /// </summary>
        [MediumSkippableFact]
        public async Task Setting_OutOfRangeAndUnreadable()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.Setting} (key, source, value) VALUES ('jobs.maxPerHour', {(int)NodeSettingSource.Platform}, 100000);");
            Assert.True((await npgsqlConnection.NodeSettingResultsAsync(null))!.First(x => x.Key == "jobs.maxPerHour").IsOutOfRange);

            await ExecuteAsync(npgsqlConnection, $"DROP TABLE {TableName.Setting};");
            Assert.Null(await npgsqlConnection.NodeSettingResultsAsync(null));
        }
    }
}
