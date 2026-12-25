using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.Interfaces;
using DiGi.Node.WebAPI.Classes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that the host runs the timer and that it finishes a pass.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSweepService_RunsInTheHost()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(withSweepService: true);
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            for (int i = 0; i < 100 && nodeWebAPIHost.SweepState.LastCompletedAt is null; i++)
            {
                await Task.Delay(100);
            }

            Assert.NotNull(nodeWebAPIHost.SweepState.LastCompletedAt);
            Assert.NotNull(nodeWebAPIHost.SweepState.LastDailyAt);
        }

        /// <summary>
        /// Verifies a pass: a job no machine can start is told once, and the default mail sender, which sends nothing, leaves every event without a time of mailing.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSweepService_CannotStart()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            Guid packageId = Guid.NewGuid();
            Guid jobId = Guid.NewGuid();
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.package (id, sha256, name, version, trust, manifest, runtime_api, min_threads, preferred_threads, processes, memory_limit_mib, idempotent, max_attempts, signature, signature_algorithm, created_by) VALUES ('{packageId}', '{packageId:N}', 'sweep.{packageId:N}', '1.0.0', 1, '{{\"Kind\": 2}}', 1, 1, 1, 1, 100, true, 3, '\\x00', 1, 3);");
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.job (id, user_id, email, package_id, target, created_by, input, status, created_at) VALUES ('{jobId}', {nodeUser.UserId}, '{nodeUser.Email}', '{packageId}', 2, 1, '{{}}', 1, now() - interval '3 minutes');");

            Assert.True(await RunAsync(nodeWebAPIHost));
            Assert.True(await RunAsync(nodeWebAPIHost));

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE job_id = '{jobId}' AND type = {(int)NodeEventType.JobCannotStart}"));
            Assert.IsType<NodeNullMailSender>(nodeWebAPIHost.Services.GetRequiredService<INodeMailSender>());
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.event WHERE emailed_at IS NOT NULL"));

            static async Task<bool> RunAsync(NodeWebAPIHost nodeWebAPIHost)
            {
                IServiceProvider serviceProvider = nodeWebAPIHost.Services;

                return await nodeWebAPIHost.Converter.RunNodeSweepAsync(
                    nodeWebAPIHost.ServiceState,
                    nodeWebAPIHost.SweepState,
                    nodeWebAPIHost.HeartbeatSignal,
                    serviceProvider.GetRequiredService<INodeMailSender>(),
                    nodeWebAPIHost.UserDirectory,
                    serviceProvider.GetRequiredService<TimeProvider>(),
                    serviceProvider.GetRequiredService<NodeServerStepQueue>());
            }
        }

        /// <summary>
        /// Verifies that reading the events raises the alarm when the timer has not finished a pass for 15 minutes, and not before.
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSweepService_StalledAlarm()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            await ExecuteAsync(npgsqlConnection, $"DELETE FROM node.alarm WHERE key = '{DiGi.Node.Constants.AlarmKey.SweepStalled}';");

            nodeWebAPIHost.SweepState.LastCompletedAt = DateTimeOffset.UtcNow.AddMinutes(-14);
            using HttpResponseMessage httpResponseMessage = await GetEventsAsync(nodeWebAPIHost, "node/user/events", token);
            Assert.True(httpResponseMessage.IsSuccessStatusCode);
            Assert.False(DiGi.Node.WebAPI.Query.IsNodeSweepStalled(nodeWebAPIHost.SweepState, DateTimeOffset.UtcNow));

            nodeWebAPIHost.SweepState.LastCompletedAt = DateTimeOffset.UtcNow.AddMinutes(-16);
            using HttpResponseMessage httpResponseMessage_Stalled = await GetEventsAsync(nodeWebAPIHost, "node/user/events", token);
            Assert.True(httpResponseMessage_Stalled.IsSuccessStatusCode);

            string? count = null;
            for (int i = 0; i < 100 && count != "1"; i++)
            {
                await Task.Delay(100);
                count = await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.alarm WHERE key = '{DiGi.Node.Constants.AlarmKey.SweepStalled}' AND over_at IS NULL");
            }

            Assert.Equal("1", count);
        }

        /// <summary>
        /// Proves D102 through the timer: without a <c>SolverVersion</c> in <c>Node.json</c> a script of another version than the server's own solver is disabled, and a value there that the version of a running job's script does not have disables that script too, while the job still completes, without the machine being marked as disputed.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeSweepService_OldSolverVersionLetsTheRunningJobFinish()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "sweep.fact.solver");
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET manifest = jsonb_set(jsonb_set(manifest, '{{Kind}}', '{(int)PackageKind.Task}'), '{{SolverVersion}}', '1') WHERE id = '{packageId}'");
            (Guid jobId, Guid claimId) = await StartedJobAsync(nodeWebAPIHost, npgsqlConnection, nodeUser, nodeId, sessionToken, packageId);

            Guid packageId_Old = await InsertOperatorPackageAsync(npgsqlConnection, "sweep.fact.solver.old");
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET manifest = jsonb_set(jsonb_set(manifest, '{{Kind}}', '{(int)PackageKind.Task}'), '{{SolverVersion}}', '0') WHERE id = '{packageId_Old}'");

            try
            {
                IServiceProvider serviceProvider = nodeWebAPIHost.Services;

                await WriteAlarmNodeConfigurationAsync("\"MinimumWindowsBuild\": 1");
                Assert.True(await nodeWebAPIHost.Converter.RunNodeSweepAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.SweepState, nodeWebAPIHost.HeartbeatSignal, serviceProvider.GetRequiredService<INodeMailSender>(), nodeWebAPIHost.UserDirectory, serviceProvider.GetRequiredService<TimeProvider>(), serviceProvider.GetRequiredService<NodeServerStepQueue>()));
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.package WHERE id = '{packageId_Old}' AND disabled_at IS NOT NULL"));
                Assert.Equal("0", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.package WHERE id = '{packageId}' AND disabled_at IS NOT NULL"));

                await WriteAlarmNodeConfigurationAsync("\"SolverVersion\": 2");

                Assert.True(await nodeWebAPIHost.Converter.RunNodeSweepAsync(nodeWebAPIHost.ServiceState, nodeWebAPIHost.SweepState, nodeWebAPIHost.HeartbeatSignal, serviceProvider.GetRequiredService<INodeMailSender>(), nodeWebAPIHost.UserDirectory, serviceProvider.GetRequiredService<TimeProvider>(), serviceProvider.GetRequiredService<NodeServerStepQueue>()));
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.package WHERE id = '{packageId}' AND disabled_at IS NOT NULL"));

                using HttpResponseMessage httpResponseMessage = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId}/complete", sessionToken, new NodeJobCompleteRequest(claimId, "{\"done\": 1}", null, null));
                Assert.Equal(NodeJobStatus.Succeeded, (await ReadAsync<NodeJobStateResult>(httpResponseMessage)).Status);
            }
            finally
            {
                await RestoreAlarmNodeConfigurationAsync();
            }

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND disputed_at IS NULL"));
        }
    }
}
