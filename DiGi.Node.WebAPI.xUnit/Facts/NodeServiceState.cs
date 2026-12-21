using DiGi.Node.Classes;
using DiGi.Node.Constants;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.WebAPI.Classes;
using Microsoft.AspNetCore.Http;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that <c>Node.json</c> is read again when it changes, and that switching the service on again starts the grace and the start time once more.
        /// </summary>
        [Fact]
        public void NodeServiceState_ReloadsAndStartsAgain()
        {
            string directory = TemporaryDirectory();
            DateTime writeTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            WriteNodeConfiguration(directory, true, null, writeTime);

            Clock clock = new();
            NodeStartupGrace nodeStartupGrace = new(TimeSpan.FromMilliseconds(200));
            NodeServiceState nodeServiceState = new(directory, nodeStartupGrace, clock);
            DateTimeOffset startedAt = nodeServiceState.StartedAt;

            Assert.True(nodeServiceState.NodeConfiguration.Enabled);

            WriteNodeConfiguration(directory, false, null, writeTime.AddMinutes(1));
            Assert.False(nodeServiceState.NodeConfiguration.Enabled);
            Assert.Equal(startedAt, nodeServiceState.StartedAt);

            System.Threading.Thread.Sleep(250);
            Assert.False(nodeStartupGrace.IsActive);

            clock.Advance(TimeSpan.FromHours(1));
            WriteNodeConfiguration(directory, true, null, writeTime.AddMinutes(2));
            Assert.True(nodeServiceState.NodeConfiguration.Enabled);
            Assert.True(nodeStartupGrace.IsActive);
            Assert.Equal(startedAt.AddHours(1), nodeServiceState.StartedAt);
        }

        /// <summary>
        /// Verifies that the node features answer 503 when <c>Node.json</c> switches them off, and also when the database cannot say whether a stop is stored.
        /// </summary>
        /// <returns>A task that completes when the fact is verified.</returns>
        [Fact]
        public async Task NodeServiceErrorAsync_SwitchedOffOrUnreadable()
        {
            string directory = TemporaryDirectory();
            NodePostgreSQLConverter nodePostgreSQLConverter = new(null);

            NodeErrorContentResult? nodeErrorContentResult_Off = await new NodeServiceState(directory).NodeServiceErrorAsync(nodePostgreSQLConverter);
            AssertError(nodeErrorContentResult_Off, StatusCodes.Status503ServiceUnavailable, NodeErrorCode.NodeServiceDisabled);

            WriteNodeConfiguration(directory, true, null, DateTime.UtcNow);
            NodeErrorContentResult? nodeErrorContentResult_Unreadable = await new NodeServiceState(directory).NodeServiceErrorAsync(nodePostgreSQLConverter);
            AssertError(nodeErrorContentResult_Unreadable, StatusCodes.Status503ServiceUnavailable, NodeErrorCode.DatabaseUnavailable);
        }

        private static void AssertError(NodeErrorContentResult? nodeErrorContentResult, int statusCode, string code)
        {
            Assert.NotNull(nodeErrorContentResult);
            Assert.Equal(statusCode, nodeErrorContentResult.StatusCode);
            Assert.Equal(Constants.Default.RetryAfterSeconds, nodeErrorContentResult.RetryAfterSeconds);
            Assert.Equal(code, Core.Convert.ToDiGi<NodeErrorResult>(nodeErrorContentResult.Content!)?.FirstOrDefault()?.Code);
        }

        private static void WriteNodeConfiguration(string directory, bool enabled, string? releasesDirectory, DateTime writeTime)
        {
            string path = Path.Combine(directory, Constants.FileName.NodeConfiguration);
            string text_ReleasesDirectory = releasesDirectory is null ? "null" : System.Text.Json.JsonSerializer.Serialize(releasesDirectory);
            File.WriteAllText(path, $"{{ \"Enabled\": {(enabled ? "true" : "false")}, \"ReleasesDirectory\": {text_ReleasesDirectory} }}");
            File.SetLastWriteTimeUtc(path, writeTime);
        }

        private sealed class Clock : TimeProvider
        {
            private DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

            public void Advance(TimeSpan timeSpan) => now += timeSpan;

            public override DateTimeOffset GetUtcNow() => now;
        }
    }
}
