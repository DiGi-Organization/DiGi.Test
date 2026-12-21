using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Classes;
using DiGi.Node.PostgreSQL.Constants;
using DiGi.Node.PostgreSQL.Enums;
using DiGi.PostgreSQL.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.PostgreSQL.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies that pairing a machine adds its accepted owner row and event once, and refuses a key already known.
        /// </summary>
        [MediumSkippableFact]
        public async Task Node_Insert_AddsOwnerOnce()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            DiGi.Node.Classes.Node node = TestNode(nodeUser);

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodeAsync(node, "key"));
            Assert.Equal(NodeInsertOutcome.Conflict, await npgsqlConnection.InsertNodeAsync(TestNode(nodeUser), "key"));
            Assert.Equal(NodeInsertOutcome.Conflict, await npgsqlConnection.InsertNodeAsync(TestNode(nodeUser, node.Id), "key_2"));

            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Node));
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.NodeAccess, $"node_id = '{node.Id}' AND role = 1 AND allow_write AND accepted_at IS NOT NULL"));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.NodePaired));

            DiGi.Node.Classes.Node? node_Stored = await npgsqlConnection.NodeAsync(node.Id);
            Assert.NotNull(node_Stored);
            Assert.Equal(nodeUser.UserId, node_Stored.UserId);
            Assert.Equal("FACT-MACHINE", node_Stored.MachineName);
            Assert.False(node_Stored.AcceptSharedJobs);

            Assert.Equal(node.Id, Assert.Single((await npgsqlConnection.NodesAsync(nodeUser.UserId))!).Id);
            Assert.Empty((await npgsqlConnection.NodesAsync(nodeUser.UserId + 1))!);
        }

        /// <summary>
        /// Verifies that machines paired at the same moment cannot exceed the limit of the account.
        /// </summary>
        [MediumSkippableFact]
        public async Task Node_Insert_LimitHoldsUnderConcurrency()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeSettingChangeResult nodeSettingChangeResult = await npgsqlConnection.SetNodeSettingAsync("nodes.maxPerAccount", NodeSettingSource.Account, nodeUser, 2, "fact");
            Assert.Equal(NodeSettingChangeOutcome.Stored, nodeSettingChangeResult.Outcome);

            ConnectionData connectionData = RequiredNodeConnectionData();
            NodeInsertOutcome[] nodeInsertOutcomes = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
            {
                await using NpgsqlConnection npgsqlConnection_Task = await OpenAsync(connectionData);
                DiGi.Node.Classes.Node node = TestNode(nodeUser);
                return await npgsqlConnection_Task.InsertNodeAsync(node, node.Id.ToString("N"));
            })));

            Assert.Equal(2, nodeInsertOutcomes.Count(x => x == NodeInsertOutcome.Inserted));
            Assert.Equal(3, nodeInsertOutcomes.Count(x => x == NodeInsertOutcome.LimitReached));
            Assert.Equal("2", await CountAsync(npgsqlConnection, TableName.Node));
        }

        /// <summary>
        /// Verifies that a heartbeat fills the columns the claim filters on, keeps them without a specification and never gives the consent to shared jobs.
        /// </summary>
        [MediumSkippableFact]
        public async Task Node_Heartbeat_DerivesTheFitColumns()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid nodeId = await InsertTestNodeAsync(npgsqlConnection, nodeUser);

            Assert.True(await npgsqlConnection.UpdateNodeHeartbeatAsync(TestNode(nodeUser, nodeId, TestNodeSpecification(), new NodeBudget(8, 8192, 20, 2), true)));
            Assert.True(await npgsqlConnection.UpdateNodeHeartbeatAsync(TestNode(nodeUser, nodeId)));

            Assert.Equal("32,65536,100,8192,31200,26100,8,8192,20,2", await ScalarAsync(npgsqlConnection,
                $"SELECT concat_ws(',', logical_processors, memory_mib, free_disk_gib, gpu_memory_mib, benchmark_multi_thread, os_build, budget_threads, budget_memory_mib, budget_disk_gib, max_concurrent_jobs) FROM {TableName.Node}"));
            Assert.Equal("False", await ScalarAsync(npgsqlConnection, $"SELECT accept_shared_jobs FROM {TableName.Node}"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET accept_shared_jobs = TRUE;");
            Assert.True(await npgsqlConnection.UpdateNodeHeartbeatAsync(TestNode(nodeUser, nodeId, acceptSharedJobs: true)));
            Assert.Equal("True", await ScalarAsync(npgsqlConnection, $"SELECT accept_shared_jobs FROM {TableName.Node}"));
            Assert.True(await npgsqlConnection.UpdateNodeHeartbeatAsync(TestNode(nodeUser, nodeId)));
            Assert.Equal("False", await ScalarAsync(npgsqlConnection, $"SELECT accept_shared_jobs FROM {TableName.Node}"));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Node} SET revoked_at = now();");
            Assert.False(await npgsqlConnection.UpdateNodeHeartbeatAsync(TestNode(nodeUser, nodeId)));
        }

        /// <summary>
        /// Verifies that a repeated request answers the job made before and that the same request id with other content is a conflict.
        /// </summary>
        [MediumSkippableFact]
        public async Task Job_RepeatedRequestId_AnswersTheSameJob()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid requestId = Guid.NewGuid();

            NodeJob nodeJob = TestNodeJob(nodeUser, packageId, requestId: requestId);
            NodeJobInsertResult nodeJobInsertResult = await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.User, null, null);
            NodeJobInsertResult nodeJobInsertResult_Repeated = await npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId, requestId: requestId, inputJson: "{ \"countyId\":1465 }"), NodeJobCreator.User, null, null);
            NodeJobInsertResult nodeJobInsertResult_Conflict = await npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId, requestId: requestId, inputJson: "{\"countyId\": 1466}"), NodeJobCreator.User, null, null);

            Assert.Equal(NodeInsertOutcome.Inserted, nodeJobInsertResult.Outcome);
            Assert.Equal(NodeInsertOutcome.Repeated, nodeJobInsertResult_Repeated.Outcome);
            Assert.Equal(nodeJob.Id, nodeJobInsertResult_Repeated.JobId);
            Assert.Equal(NodeInsertOutcome.Conflict, nodeJobInsertResult_Conflict.Outcome);
            Assert.Equal("1", await CountAsync(npgsqlConnection, TableName.Job));
            Assert.Equal("1", await EventCountAsync(npgsqlConnection, NodeEventType.JobCreated));
        }

        /// <summary>
        /// Verifies that jobs created at the same moment cannot exceed the limit of active jobs, and that the limit per hour holds.
        /// </summary>
        [MediumSkippableFact]
        public async Task Job_Limits_HoldUnderConcurrency()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("workflows.maxRunning", NodeSettingSource.Platform, null, 2, "fact")).Outcome);
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxActive", NodeSettingSource.Account, nodeUser, 2, "fact")).Outcome);

            ConnectionData connectionData = RequiredNodeConnectionData();
            NodeJobInsertResult[] nodeJobInsertResults = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(async () =>
            {
                await using NpgsqlConnection npgsqlConnection_Task = await OpenAsync(connectionData);
                return await npgsqlConnection_Task.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId), NodeJobCreator.User, null, null);
            })));

            Assert.Equal(2, nodeJobInsertResults.Count(x => x.Outcome == NodeInsertOutcome.Inserted));
            Assert.Equal(3, nodeJobInsertResults.Count(x => x.Outcome == NodeInsertOutcome.LimitReached));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = {(int)NodeJobStatus.Succeeded};");
            Assert.Equal(NodeSettingChangeOutcome.Stored, (await npgsqlConnection.SetNodeSettingAsync("jobs.maxPerHour", NodeSettingSource.Account, nodeUser, 2, "fact")).Outcome);
            Assert.Equal(NodeInsertOutcome.LimitReached, (await npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId), NodeJobCreator.User, null, null)).Outcome);

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET created_at = now() - interval '61 minutes';");
            Assert.Equal(NodeInsertOutcome.Inserted, (await npgsqlConnection.InsertNodeJobAsync(TestNodeJob(nodeUser, packageId), NodeJobCreator.User, null, null)).Outcome);
        }

        /// <summary>
        /// Verifies that nothing is created while the service is stopped, for another account's package or machine, or with an input that is not allowed.
        /// </summary>
        [MediumSkippableFact]
        public async Task Job_Refusals()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid packageId_Other = await InsertTestPackageAsync(npgsqlConnection, nodeUser: nodeUser_Other);
            Guid nodeId_Other = await InsertTestNodeAsync(npgsqlConnection, nodeUser_Other);

            async Task<NodeInsertOutcome> OutcomeAsync(NodeJob nodeJob)
            {
                return (await npgsqlConnection.InsertNodeJobAsync(nodeJob, NodeJobCreator.User, null, null)).Outcome;
            }

            Assert.Equal(NodeInsertOutcome.NotFound, await OutcomeAsync(TestNodeJob(nodeUser, packageId_Other)));
            Assert.Equal(NodeInsertOutcome.NotFound, await OutcomeAsync(TestNodeJob(nodeUser, packageId, nodeId_Other)));
            Assert.Equal(NodeInsertOutcome.Invalid, await OutcomeAsync(TestNodeJob(nodeUser, packageId, inputJson: "{")));
            Assert.Equal(NodeInsertOutcome.Invalid, await OutcomeAsync(TestNodeJob(nodeUser, packageId, inputJson: $"\"{new string('x', 256 * 1024)}\"")));
            Assert.Equal(NodeInsertOutcome.Invalid, await OutcomeAsync(TestNodeJob(nodeUser, packageId, memoryLimitMiB: 4097)));

            await ExecuteAsync(npgsqlConnection, $"INSERT INTO {TableName.ServiceStop} (id, stop_reason) VALUES (gen_random_uuid(), 'fact');");
            Assert.Equal(NodeInsertOutcome.Unavailable, await OutcomeAsync(TestNodeJob(nodeUser, packageId)));
            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.ServiceStop} SET resumed_at = now();");

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Package} SET disabled_at = now() WHERE id = '{packageId}';");
            Assert.Equal(NodeInsertOutcome.NotFound, await OutcomeAsync(TestNodeJob(nodeUser, packageId)));

            Assert.Equal("0", await CountAsync(npgsqlConnection, TableName.Job));
        }

        /// <summary>
        /// Verifies that an account reads only its own jobs and that a claim whose lease ran out reads as interrupted, except in the startup grace.
        /// </summary>
        [MediumSkippableFact]
        public async Task Job_Reads_AreFilteredAndDerived()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            await using TestUserDirectory testUserDirectory = await TestUserDirectoryAsync();
            NodeUser nodeUser = await testUserDirectory.CreateUserAsync();
            NodeUser nodeUser_Other = await testUserDirectory.CreateUserAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid jobId = await InsertTestNodeJobAsync(npgsqlConnection, nodeUser, packageId);
            await InsertTestNodeJobAsync(npgsqlConnection, nodeUser_Other, packageId);

            Assert.Equal(jobId, Assert.Single((await npgsqlConnection.NodeJobsAsync(nodeUser.UserId))!).Id);
            Assert.Null(await npgsqlConnection.NodeJobAsync(jobId, nodeUser_Other.UserId));

            await ExecuteAsync(npgsqlConnection, $"UPDATE {TableName.Job} SET status = {(int)NodeJobStatus.Running}, claimed_at = now() - interval '121 seconds';");

            Assert.Equal(NodeJobStatus.Interrupted, (await npgsqlConnection.NodeJobAsync(jobId, nodeUser.UserId))!.Status);
            Assert.Equal(NodeJobStatus.Interrupted, Assert.Single((await npgsqlConnection.NodeJobsAsync(nodeUser.UserId))!).Status);
            Assert.Equal(NodeJobStatus.Running, (await npgsqlConnection.NodeJobAsync(jobId, nodeUser.UserId, DateTimeOffset.UtcNow.AddMinutes(3)))!.Status);
        }

        /// <summary>
        /// Verifies that a package is stored once, with the columns of its manifest, and that a step is idempotent.
        /// </summary>
        [MediumSkippableFact]
        public async Task Package_Insert_TakesColumnsFromTheManifest()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            PackageManifest packageManifest = TestPackageManifest("digi.fact.columns", machineRequirement: new MachineRequirement(4, 8192, 2, null, 4096, 1000, null, null), packageExecution: new PackageExecution(false, false, 3, false));

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodePackageAsync(Guid.NewGuid(), packageManifest, "hash", new byte[64], NodeSignatureAlgorithm.EcdsaP256Sha256, [1], null, null, NodePackageCreator.Pipeline, null));
            Assert.Equal(NodeInsertOutcome.Repeated, await npgsqlConnection.InsertNodePackageAsync(Guid.NewGuid(), packageManifest, "hash", new byte[64], NodeSignatureAlgorithm.EcdsaP256Sha256, [1], null, null, NodePackageCreator.Pipeline, null));
            Assert.Equal(NodeInsertOutcome.Conflict, await npgsqlConnection.InsertNodePackageAsync(Guid.NewGuid(), packageManifest, "hash_2", new byte[64], NodeSignatureAlgorithm.EcdsaP256Sha256, [1], null, null, NodePackageCreator.Pipeline, null));

            Assert.Equal("4,8192,2,4096,1000,2,0,1,4096,t,t,t,3", await ScalarAsync(npgsqlConnection,
                $"SELECT concat_ws(',', min_logical_processors, min_memory_mib, min_free_disk_gib, min_gpu_memory_mib, min_benchmark_multi_thread, min_threads, preferred_threads, processes, memory_limit_mib, requires_gpu, allow_on_battery, idempotent, max_attempts) FROM {TableName.Package}"));
        }

        /// <summary>
        /// Verifies that the signature of a manifest is still valid for the manifest read back from the database.
        /// </summary>
        [MediumSkippableFact]
        public async Task Package_Manifest_VerifiesAfterRoundTrip()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            using ECDsa eCDsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            PackageManifest packageManifest = TestPackageManifest("digi.fact.signed");
            byte[] bytes = packageManifest.ToSystem_Bytes()!;

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodePackageAsync(Guid.NewGuid(), packageManifest, "hash", eCDsa.SignData(bytes, HashAlgorithmName.SHA256), NodeSignatureAlgorithm.EcdsaP256Sha256, [1], null, null, NodePackageCreator.Pipeline, null));

            string manifest = (await ScalarAsync(npgsqlConnection, $"SELECT manifest::text FROM {TableName.Package}"))!;
            byte[] signature = System.Convert.FromBase64String((await ScalarAsync(npgsqlConnection, $"SELECT translate(encode(signature, 'base64'), E'\\n', '') FROM {TableName.Package}"))!);
            byte[] bytes_Stored = DiGi.Core.Convert.ToDiGi<PackageManifest>(manifest)!.First().ToSystem_Bytes()!;

            Assert.Equal(bytes, bytes_Stored);
            Assert.True(eCDsa.VerifyData(bytes_Stored, signature, HashAlgorithmName.SHA256));
        }

        /// <summary>
        /// Verifies that the content of a package comes from the database or from its file, and that a missing file answers null.
        /// </summary>
        [MediumSkippableFact]
        public async Task Package_Content_MissingFileIsAnAnswer()
        {
            await using NpgsqlConnection npgsqlConnection = await OpenEmptyNodeDatabaseAsync();
            Guid packageId = await InsertTestPackageAsync(npgsqlConnection);
            Guid packageId_File = Guid.NewGuid();
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"node-fact-{packageId_File:N}.zip");

            Assert.Equal(NodeInsertOutcome.Inserted, await npgsqlConnection.InsertNodePackageAsync(packageId_File, TestPackageManifest("digi.fact.file"), "hash", new byte[64], NodeSignatureAlgorithm.EcdsaP256Sha256, null, path, null, NodePackageCreator.Pipeline, null));

            Assert.Equal([1, 2, 3], (await npgsqlConnection.NodePackageContentAsync(packageId))!);
            Assert.Null(await npgsqlConnection.NodePackageContentAsync(packageId_File));
            Assert.Null(await npgsqlConnection.NodePackageContentAsync(Guid.NewGuid()));

            await System.IO.File.WriteAllBytesAsync(path, [4, 5]);
            try
            {
                Assert.Equal([4, 5], (await npgsqlConnection.NodePackageContentAsync(packageId_File))!);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }
    }
}
