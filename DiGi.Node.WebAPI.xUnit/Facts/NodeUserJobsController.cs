using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves <c>POST node/user/jobs</c> (04 §6): a session alone creates a queued job; a repeated <c>requestId</c> answers that job and creates no second one; the same <c>requestId</c> with another input answers 409; <c>X-DiGi-Subject: Assistant</c> is recorded as the assistant and an unknown value answers 400; the input is checked against the parameter schema of the manifest; more than 256 KiB answers 413.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_Create()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            string parametersJson = "{\"type\":\"object\",\"required\":[\"name\"],\"properties\":{\"name\":{\"type\":\"string\"}},\"additionalProperties\":false}";
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "CreateFact", "1.0.0", parametersJson, null, null, null);

            Guid requestId = Guid.NewGuid();
            using HttpResponseMessage httpResponseMessage = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{\"name\":\"a\"}", requestId);
            NodeJob nodeJob = await ReadAsync<NodeJob>(httpResponseMessage);
            Assert.Equal((NodeJobStatus.Queued, packageId, nodeId, nodeUser.UserId), (nodeJob.Status, nodeJob.PackageId, nodeJob.NodeId!.Value, nodeJob.UserId));

            using HttpResponseMessage httpResponseMessage_Repeated = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{\"name\":\"a\"}", requestId);
            Assert.Equal(nodeJob.Id, (await ReadAsync<NodeJob>(httpResponseMessage_Repeated)).Id);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.job"));

            using HttpResponseMessage httpResponseMessage_Conflict = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{\"name\":\"b\"}", requestId);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.Conflict, (await ReadAsync<NodeErrorResult>(httpResponseMessage_Conflict, HttpStatusCode.Conflict)).Code);

            // Who asks is read from the header, never from the body.
            NodeJobCreateRequest nodeJobCreateRequest = new(packageId, NodeJobTarget.Node, nodeId, "{\"name\":\"a\"}", Guid.NewGuid());
            using HttpResponseMessage httpResponseMessage_Assistant = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/jobs", token, nodeJobCreateRequest, DiGi.Node.Constants.HeaderName.SubjectAssistant);
            // The AI Assistant asks first (19 §5): its job is accepted and waits for the user's answer.
            NodeJob nodeJob_Assistant = await ReadAsync<NodeJob>(httpResponseMessage_Assistant, HttpStatusCode.Accepted);
            Assert.Equal(NodeJobStatus.AwaitingApproval, nodeJob_Assistant.Status);
            Assert.Equal(
                (((int)NodeJobCreator.User).ToString(CultureInfo.InvariantCulture), ((int)NodeJobCreator.Assistant).ToString(CultureInfo.InvariantCulture)),
                (await ScalarAsync(npgsqlConnection, $"SELECT created_by FROM node.job WHERE id = '{nodeJob.Id}'"), await ScalarAsync(npgsqlConnection, $"SELECT created_by FROM node.job WHERE id = '{nodeJob_Assistant.Id}'")));

            using HttpResponseMessage httpResponseMessage_Unknown = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/jobs", token, new NodeJobCreateRequest(packageId, NodeJobTarget.Node, nodeId, "{\"name\":\"a\"}", Guid.NewGuid()), "Robot");
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_Unknown.StatusCode);

            // The parameter schema of the manifest (06 §2).
            using HttpResponseMessage httpResponseMessage_Missing = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Contains("name is required", (await ReadAsync<NodeErrorResult>(httpResponseMessage_Missing, HttpStatusCode.BadRequest)).Message);

            using HttpResponseMessage httpResponseMessage_Extra = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{\"name\":\"a\",\"other\":1}", Guid.NewGuid());
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_Extra.StatusCode);

            // The limit is of bytes: an input of 256 KiB is taken, one byte more is not.
            string inputJson_Limit = $"{{\"name\":\"{new string('x', DiGi.Node.Constants.Limit.InputJsonBytes - 11)}\"}}";
            Assert.Equal(DiGi.Node.Constants.Limit.InputJsonBytes, System.Text.Encoding.UTF8.GetByteCount(inputJson_Limit));
            using HttpResponseMessage httpResponseMessage_AtLimit = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, inputJson_Limit, Guid.NewGuid());
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_AtLimit.StatusCode);

            using HttpResponseMessage httpResponseMessage_TooLarge = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, inputJson_Limit + " ", Guid.NewGuid());
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, httpResponseMessage_TooLarge.StatusCode);

            Assert.Equal("3", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.job"));
        }

        /// <summary>
        /// Proves the refusals of <c>POST node/user/jobs</c> (04 §6): 400 with the reasons for an explicit machine the script does not fit; 404 for a machine without a grant of the caller and for another account's package; 409 with the id of the newest version for a disabled one. None of them creates a job.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_CreateRefusals()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            (Guid nodeId_Other, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser_Other);

            PackageRequirements packageRequirements = new(new MachineRequirement(null, 999999, null, null, null, null, null, null), null);
            Guid packageId_Heavy = await InsertUserRoutePackageAsync(npgsqlConnection, "HeavyFact", "1.0.0", null, null, packageRequirements, null);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "RefusalFact", "1.0.0", null, null, null, null);
            Guid packageId_Other = await InsertUserRoutePackageAsync(npgsqlConnection, "OtherFact", "1.0.0", null, null, null, nodeUser_Other);

            using HttpResponseMessage httpResponseMessage_Fit = await PostJobAsync(nodeWebAPIHost, token, packageId_Heavy, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Contains("Not enough memory", (await ReadAsync<NodeErrorResult>(httpResponseMessage_Fit, HttpStatusCode.BadRequest)).Message);

            using HttpResponseMessage httpResponseMessage_OtherNode = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId_Other, "{}", Guid.NewGuid());
            using HttpResponseMessage httpResponseMessage_NoNode = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, Guid.NewGuid(), "{}", Guid.NewGuid());
            using HttpResponseMessage httpResponseMessage_OtherPackage = await PostJobAsync(nodeWebAPIHost, token, packageId_Other, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            using HttpResponseMessage httpResponseMessage_NoPackage = await PostJobAsync(nodeWebAPIHost, token, Guid.NewGuid(), NodeJobTarget.OwnNodes, null, "{}", Guid.NewGuid());
            Assert.Equal(
                (HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound),
                (httpResponseMessage_OtherNode.StatusCode, httpResponseMessage_NoNode.StatusCode, httpResponseMessage_OtherPackage.StatusCode, httpResponseMessage_NoPackage.StatusCode));

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET disabled_at = now() WHERE id = '{packageId}'");
            Guid packageId_Newest = await InsertUserRoutePackageAsync(npgsqlConnection, "RefusalFact", "2.0.0", null, null, null, null);
            using HttpResponseMessage httpResponseMessage_Disabled = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            NodePackageDisabledResult nodePackageDisabledResult = await ReadAsync<NodePackageDisabledResult>(httpResponseMessage_Disabled, HttpStatusCode.Conflict);
            Assert.Equal((DiGi.Node.Constants.NodeErrorCode.PackageDisabled, packageId_Newest), (nodePackageDisabledResult.Code, nodePackageDisabledResult.PackageId!.Value));

            Assert.Equal("0", await ScalarAsync(npgsqlConnection, "SELECT count(*) FROM node.job"));
        }

        /// <summary>
        /// Proves that a script reading files the user picks is refused with 400 unless the caller owns every machine the job could go to (04 §6, 07 §3): an explicit machine of somebody else, and a target that includes a machine shared with the caller. An own machine alone is accepted.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_FilesReadUserPicked()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Owner = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            (Guid nodeId_Shared, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser_Owner);
            await ShareMachineAsync(npgsqlConnection, nodeId_Shared, nodeUser, false);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "FilesFact", "1.0.0", null, DiGi.Node.Constants.Capability.FilesReadUserPicked, null, null);

            using HttpResponseMessage httpResponseMessage_Own = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            using HttpResponseMessage httpResponseMessage_OwnNodes = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.OwnNodes, null, "{}", Guid.NewGuid());
            using HttpResponseMessage httpResponseMessage_Shared = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId_Shared, "{}", Guid.NewGuid());
            Assert.Equal(
                (HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.BadRequest),
                (httpResponseMessage_Own.StatusCode, httpResponseMessage_OwnNodes.StatusCode, httpResponseMessage_Shared.StatusCode));

            using HttpResponseMessage httpResponseMessage_Any = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.AnyAccessibleNode, null, "{}", Guid.NewGuid());
            string detail = string.Empty;
            if (httpResponseMessage_Any.StatusCode == HttpStatusCode.OK)
            {
                Guid jobId = (await ReadAsync<NodeJob>(httpResponseMessage_Any)).Id;
                bool? claimable = await DiGi.Node.PostgreSQL.Query.HasClaimableNodeJobAsync(npgsqlConnection, nodeId_Shared, null, jobId);
                detail = $"The job was created, and the claim would give it to the shared machine: {claimable}.";
            }

            Assert.True(httpResponseMessage_Any.StatusCode == HttpStatusCode.BadRequest, $"{(int)httpResponseMessage_Any.StatusCode} instead of 400. {detail}");
        }

        /// <summary>
        /// Proves the limits of 04 §8 on job creation: the 21st job that waits or runs, and the 61st created within an hour, answer 429 with <c>RateLimited</c> and, as every 429 of the service, a <c>Retry-After</c> header; a job older than an hour is not counted.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_Limits()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "LimitFact", "1.0.0", null, null, null, null);

            // 19 waiting jobs: the 20th is taken, the 21st is not.
            await InsertJobRowsAsync(npgsqlConnection, nodeUser, packageId, nodeId, NodeJobStatus.Queued, 19);
            using HttpResponseMessage httpResponseMessage_Twentieth = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Twentieth.StatusCode);
            using HttpResponseMessage httpResponseMessage_Active = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.RateLimited, (await ReadAsync<NodeErrorResult>(httpResponseMessage_Active, HttpStatusCode.TooManyRequests)).Code);

            // 59 jobs of this hour, all ended: the 60th is taken, the 61st is not.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)NodeJobStatus.Canceled}");
            await InsertJobRowsAsync(npgsqlConnection, nodeUser, packageId, nodeId, NodeJobStatus.Canceled, 39);
            using HttpResponseMessage httpResponseMessage_Sixtieth = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Sixtieth.StatusCode);
            using HttpResponseMessage httpResponseMessage_Hour = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Equal(HttpStatusCode.TooManyRequests, httpResponseMessage_Hour.StatusCode);

            // A job that leaves the hour makes room again.
            await ExecuteAsync(npgsqlConnection, "UPDATE node.job SET created_at = created_at - interval '2 hours' WHERE id = (SELECT id FROM node.job WHERE status = 12 LIMIT 1)");
            using HttpResponseMessage httpResponseMessage_Later = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Later.StatusCode);

            Assert.True(httpResponseMessage_Active.Headers.RetryAfter is not null && httpResponseMessage_Hour.Headers.RetryAfter is not null, "A 429 of the job limits carries no Retry-After header.");
        }

        /// <summary>
        /// Proves the 24-hour rule (04 §6, 07 T3): a machine paired less than 24 h ago is not given a job for <c>OwnNodes</c> and gets no head start for it, while a job that names it is accepted and claimed; once the machine is older, it claims the waiting <c>OwnNodes</c> job.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_NewMachine()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "AgeFact", "1.0.0", null, null, null, null);

            using HttpResponseMessage httpResponseMessage_OwnNodes = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.OwnNodes, null, "{}", Guid.NewGuid());
            NodeJob nodeJob_OwnNodes = await ReadAsync<NodeJob>(httpResponseMessage_OwnNodes);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE id = '{nodeJob_OwnNodes.Id}' AND preferred_node_id IS NULL"));
            using HttpResponseMessage httpResponseMessage_Claim = await PostJsonAsync(nodeWebAPIHost, "node/jobs/claim", sessionToken, null);
            Assert.Equal(HttpStatusCode.NoContent, httpResponseMessage_Claim.StatusCode);

            using HttpResponseMessage httpResponseMessage_Node = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            NodeJob nodeJob_Node = await ReadAsync<NodeJob>(httpResponseMessage_Node);
            Assert.Equal(nodeJob_Node.Id, (await ClaimAsync(nodeWebAPIHost, sessionToken)).JobId);

            // The claimed job holds every thread of the machine; it ends, so the machine is free again.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)NodeJobStatus.Succeeded}, finished_at = now() WHERE id = '{nodeJob_Node.Id}'");
            using HttpResponseMessage httpResponseMessage_Still = await PostJsonAsync(nodeWebAPIHost, "node/jobs/claim", sessionToken, null);
            Assert.Equal(HttpStatusCode.NoContent, httpResponseMessage_Still.StatusCode);

            await AgeMachineAsync(npgsqlConnection, nodeId);
            Assert.Equal(nodeJob_OwnNodes.Id, (await ClaimAsync(nodeWebAPIHost, sessionToken)).JobId);
        }

        /// <summary>
        /// Proves the head start of D57 (04 §3.4): a job any of two free machines may run is stored with one of them as <c>preferred_node_id</c>; that machine's held heartbeat is woken at once, the other one only when the head start ends.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_HeadStart()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId_First, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            (Guid nodeId_Second, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            await AgeMachineAsync(npgsqlConnection, nodeId_First);
            await AgeMachineAsync(npgsqlConnection, nodeId_Second);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "HeadStartFact", "1.0.0", null, null, null, null);

            TaskCompletionSource<bool> taskCompletionSource_First = nodeWebAPIHost.HeartbeatSignal.Register(nodeId_First);
            TaskCompletionSource<bool> taskCompletionSource_Second = nodeWebAPIHost.HeartbeatSignal.Register(nodeId_Second);

            using HttpResponseMessage httpResponseMessage = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.OwnNodes, null, "{}", Guid.NewGuid());
            NodeJob nodeJob = await ReadAsync<NodeJob>(httpResponseMessage);
            string? preferredNodeId = await ScalarAsync(npgsqlConnection, $"SELECT preferred_node_id FROM node.job WHERE id = '{nodeJob.Id}' AND preferred_until > now() - interval '10 seconds'");
            Assert.False(string.IsNullOrEmpty(preferredNodeId), "The job got no head start.");
            Guid nodeId_Preferred = Guid.Parse(preferredNodeId!);
            Assert.Contains(nodeId_Preferred, new[] { nodeId_First, nodeId_Second });

            (TaskCompletionSource<bool> taskCompletionSource_Preferred, TaskCompletionSource<bool> taskCompletionSource_Other) = nodeId_Preferred == nodeId_First ? (taskCompletionSource_First, taskCompletionSource_Second) : (taskCompletionSource_Second, taskCompletionSource_First);
            Assert.True(taskCompletionSource_Preferred.Task.IsCompleted, "The machine with the head start was not woken.");
            Assert.False(taskCompletionSource_Other.Task.IsCompleted, "The other machine was woken before the head start ended.");
            Assert.True(await taskCompletionSource_Other.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        /// <summary>
        /// Proves the two reads of the jobs (04 §6): the state filter, <c>take</c> clamped to 1-200 with 50 by default, 400 for a value that is no state, and one job with its log lines oldest first; another account's job answers 404 and is not listed.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_ListAndRead()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "ListFact", "1.0.0", null, null, null, null);

            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await InsertJobRowsAsync(npgsqlConnection, nodeUser, packageId, nodeId, NodeJobStatus.Canceled, 200);
            await InsertJobRowsAsync(npgsqlConnection, nodeUser_Other, packageId, nodeId, NodeJobStatus.Queued, 1);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.job_log (job_id, seq, at, level, message) VALUES ('{jobId}', 2, now(), 1, 'second'), ('{jobId}', 1, now(), 1, 'first')");

            async Task<List<NodeJob>> ListAsync(string query)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/jobs" + query, token);
                return (await ReadAsync<NodeJobsResult>(httpResponseMessage)).NodeJobs ?? [];
            }

            Assert.Equal(jobId, Assert.Single(await ListAsync($"?state={(int)NodeJobStatus.Queued}")).Id);
            Assert.All(await ListAsync($"?state={(int)NodeJobStatus.Canceled}"), x => Assert.Equal(NodeJobStatus.Canceled, x.Status));
            Assert.Empty(await ListAsync($"?state={(int)NodeJobStatus.Succeeded}"));
            Assert.Equal(
                (50, 1, 1, 200),
                ((await ListAsync(string.Empty)).Count, (await ListAsync("?take=0")).Count, (await ListAsync("?take=1")).Count, (await ListAsync("?take=1000")).Count));
            Assert.All(await ListAsync("?take=200"), x => Assert.Equal(nodeUser.UserId, x.UserId));

            using HttpResponseMessage httpResponseMessage_Undefined = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/jobs?state=0", token);
            using HttpResponseMessage httpResponseMessage_Unknown = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/jobs?state=99", token);
            using HttpResponseMessage httpResponseMessage_Text = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/jobs?state=abc", token);
            Assert.Equal(
                (HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest),
                (httpResponseMessage_Undefined.StatusCode, httpResponseMessage_Unknown.StatusCode, httpResponseMessage_Text.StatusCode));

            // A job of a workflow is left out for a caller that asks only for the others (DiGi.User.WebAPI.UI#8).
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET workflow_id = gen_random_uuid(), step_id = 'solve' WHERE id = '{jobId}'");
            Assert.Empty(await ListAsync($"?state={(int)NodeJobStatus.Queued}&standalone=true"));
            Assert.Equal(jobId, Assert.Single(await ListAsync($"?state={(int)NodeJobStatus.Queued}&standalone=false")).Id);

            using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/jobs/{jobId}", token);
            NodeJobDetailsResult nodeJobDetailsResult = await ReadAsync<NodeJobDetailsResult>(httpResponseMessage);
            Assert.Equal(jobId, nodeJobDetailsResult.NodeJob!.Id);
            Assert.Equal(["first", "second"], nodeJobDetailsResult.LogLines);

            using HttpResponseMessage httpResponseMessage_Other = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/jobs/{jobId}", SessionOf(nodeWebAPIHost, nodeUser_Other));
            using HttpResponseMessage httpResponseMessage_Missing = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/jobs/{Guid.NewGuid()}", token);
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (httpResponseMessage_Other.StatusCode, httpResponseMessage_Missing.StatusCode));
        }

        /// <summary>
        /// Proves <c>POST node/user/jobs/{id}/cancel</c> (04 §5, §6): a queued job ends <c>Canceled</c> at once and a repeat answers 200; an ended job answers 409; another account's job answers 404 and stays as it was; a request without a JSON content type answers 400.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_Cancel()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "CancelFact", "1.0.0", null, null, null, null);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid jobId_Ended = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)NodeJobStatus.Succeeded}, finished_at = now() WHERE id = '{jobId_Ended}'");

            using HttpResponseMessage httpResponseMessage_Other = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId}/cancel", SessionOf(nodeWebAPIHost, nodeUser_Other));
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Other.StatusCode);

            using HttpRequestMessage httpRequestMessage_NoType = new(HttpMethod.Post, $"node/user/jobs/{jobId}/cancel");
            httpRequestMessage_NoType.Headers.Authorization = new("Bearer", token);
            using HttpResponseMessage httpResponseMessage_NoType = await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage_NoType);
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_NoType.StatusCode);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT status FROM node.job WHERE id = '{jobId}'"));

            using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId}/cancel", token);
            NodeJobStateResult nodeJobStateResult = await ReadAsync<NodeJobStateResult>(httpResponseMessage);
            Assert.Equal((jobId, NodeJobStatus.Canceled, NodeJobReason.User), (nodeJobStateResult.JobId, nodeJobStateResult.Status, nodeJobStateResult.Reason));

            using HttpResponseMessage httpResponseMessage_Repeated = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId}/cancel", token);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Repeated.StatusCode);

            using HttpResponseMessage httpResponseMessage_Ended = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId_Ended}/cancel", token);
            Assert.Equal(HttpStatusCode.Conflict, httpResponseMessage_Ended.StatusCode);
        }

        /// <summary>
        /// Proves <c>POST node/user/jobs/{id}/rerun</c> (04 §6, D102): an <c>Expired</c>, <c>Failed</c> or <c>Canceled</c> job becomes a new job with the same input that resumes from it and its checkpoint, any other state answers 409 and another account's job 404; another script answers 400; a disabled version answers 409 with the newest one, which sent as <c>packageId</c> starts without the checkpoint.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_Rerun()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "RerunFact", "1.0.0", null, null, null, null);
            Guid packageId_OtherScript = await InsertUserRoutePackageAsync(npgsqlConnection, "OtherScriptFact", "1.0.0", null, null, null, null);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET input = '{{\"a\": 1}}', checkpoint = '{{\"tile\": 3}}' WHERE id = '{jobId}'");

            async Task<HttpResponseMessage> RerunAsync(Guid id, Guid? packageId_Rerun = null, Guid? requestId = null)
            {
                return await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{id}/rerun", token, new NodeJobRerunRequest(packageId_Rerun, requestId));
            }

            foreach (NodeJobStatus nodeJobStatus in new[] { NodeJobStatus.Queued, NodeJobStatus.Succeeded })
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)nodeJobStatus} WHERE id = '{jobId}'");
                using HttpResponseMessage httpResponseMessage_Refused = await RerunAsync(jobId);
                Assert.Equal((nodeJobStatus, HttpStatusCode.Conflict), (nodeJobStatus, httpResponseMessage_Refused.StatusCode));
            }

            foreach (NodeJobStatus nodeJobStatus in new[] { NodeJobStatus.Expired, NodeJobStatus.Failed, NodeJobStatus.Canceled })
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)nodeJobStatus}, finished_at = now() WHERE id = '{jobId}'");
                using HttpResponseMessage httpResponseMessage = await RerunAsync(jobId);
                NodeJob nodeJob = await ReadAsync<NodeJob>(httpResponseMessage);
                Assert.NotEqual(jobId, nodeJob.Id);
                Assert.Equal((NodeJobStatus.Queued, packageId, nodeId), (nodeJob.Status, nodeJob.PackageId, nodeJob.NodeId!.Value));
                Assert.Equal(1, JsonNode.Parse(nodeJob.InputJson!)!["a"]!.GetValue<int>());
                Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE id = '{nodeJob.Id}' AND resume_from_job_id = '{jobId}' AND checkpoint = '{{\"tile\": 3}}'"));
            }

            // A repeated click answers the job it already made.
            Guid requestId_Repeated = Guid.NewGuid();
            using HttpResponseMessage httpResponseMessage_First = await RerunAsync(jobId, null, requestId_Repeated);
            using HttpResponseMessage httpResponseMessage_Again = await RerunAsync(jobId, null, requestId_Repeated);
            Assert.Equal((await ReadAsync<NodeJob>(httpResponseMessage_First)).Id, (await ReadAsync<NodeJob>(httpResponseMessage_Again)).Id);

            using HttpResponseMessage httpResponseMessage_Other = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId}/rerun", SessionOf(nodeWebAPIHost, nodeUser_Other));
            using HttpResponseMessage httpResponseMessage_Script = await RerunAsync(jobId, packageId_OtherScript);
            using HttpResponseMessage httpResponseMessage_Missing = await RerunAsync(jobId, Guid.NewGuid());
            Assert.Equal(
                (HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.NotFound),
                (httpResponseMessage_Other.StatusCode, httpResponseMessage_Script.StatusCode, httpResponseMessage_Missing.StatusCode));

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET disabled_at = now() WHERE id = '{packageId}'");
            Guid packageId_Newest = await InsertUserRoutePackageAsync(npgsqlConnection, "RerunFact", "2.0.0", null, null, null, null);
            using HttpResponseMessage httpResponseMessage_Disabled = await RerunAsync(jobId);
            Assert.Equal(packageId_Newest, (await ReadAsync<NodePackageDisabledResult>(httpResponseMessage_Disabled, HttpStatusCode.Conflict)).PackageId);

            using HttpResponseMessage httpResponseMessage_Newest = await RerunAsync(jobId, packageId_Newest);
            NodeJob nodeJob_Newest = await ReadAsync<NodeJob>(httpResponseMessage_Newest);
            Assert.Equal(packageId_Newest, nodeJob_Newest.PackageId);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.job WHERE id = '{nodeJob_Newest.Id}' AND checkpoint IS NULL"));
        }

        /// <summary>
        /// Proves the cancel route for a job a machine holds (04 §5.1): a running job becomes <c>CancelRequested</c> until the machine confirms, and an interrupted one, which no machine is running, is <c>Canceled</c> at once together with its claim.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_CancelRunningAndInterrupted()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertOperatorPackageAsync(npgsqlConnection, "userjobs.fact.cancel");

            (Guid jobId_Interrupted, Guid claimId_Interrupted) = await StartedJobAsync(nodeWebAPIHost, npgsqlConnection, nodeUser, nodeId, sessionToken, packageId);
            using HttpResponseMessage httpResponseMessage_Abandon = await PostJsonAsync(nodeWebAPIHost, $"node/jobs/{jobId_Interrupted}/abandon", sessionToken, new NodeJobAbandonRequest(claimId_Interrupted, NodeJobReason.Shutdown, true, null));
            Assert.Equal(NodeJobStatus.Interrupted, (await ReadAsync<NodeJobStateResult>(httpResponseMessage_Abandon)).Status);
            // The interrupted job keeps its part of the budget (DiGi.Node#43), so it is made small enough for a second job beside it.
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET reserved_threads = 1 WHERE id = '{jobId_Interrupted}'");
            (Guid jobId_Running, _) = await StartedJobAsync(nodeWebAPIHost, npgsqlConnection, nodeUser, nodeId, sessionToken, packageId);

            using HttpResponseMessage httpResponseMessage_Running = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId_Running}/cancel", token);
            Assert.Equal(NodeJobStatus.CancelRequested, (await ReadAsync<NodeJobStateResult>(httpResponseMessage_Running)).Status);

            using HttpResponseMessage httpResponseMessage_Interrupted = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{jobId_Interrupted}/cancel", token);
            Assert.Equal(NodeJobStatus.Canceled, (await ReadAsync<NodeJobStateResult>(httpResponseMessage_Interrupted)).Status);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.job_claim WHERE id = '{claimId_Interrupted}' AND end_status = {(int)NodeJobStatus.Canceled} AND reason = {(int)NodeJobReason.User}"));
        }

        /// <summary>
        /// Proves that the list of jobs carries no payload: <c>GET node/user/jobs</c> answers every job without its input, checkpoint and result, and <c>GET node/user/jobs/{id}</c> still has all three.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserJobsController_ListCarriesNoPayload()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "PayloadFact", "1.0.0", null, null, null, null);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET input = '{{\"in\": 1}}', checkpoint = '{{\"check\": 2}}', result = '{{\"out\": 3}}' WHERE id = '{jobId}'");

            using HttpResponseMessage httpResponseMessage_List = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/jobs", token);
            NodeJob nodeJob_Listed = Assert.Single((await ReadAsync<NodeJobsResult>(httpResponseMessage_List)).NodeJobs!);
            Assert.Equal(jobId, nodeJob_Listed.Id);
            Assert.Null(nodeJob_Listed.InputJson);
            Assert.Null(nodeJob_Listed.CheckpointJson);
            Assert.Null(nodeJob_Listed.ResultJson);

            using HttpResponseMessage httpResponseMessage_One = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/jobs/{jobId}", token);
            NodeJob nodeJob = (await ReadAsync<NodeJobDetailsResult>(httpResponseMessage_One)).NodeJob!;
            Assert.Contains("\"in\"", nodeJob.InputJson);
            Assert.Contains("\"check\"", nodeJob.CheckpointJson);
            Assert.Contains("\"out\"", nodeJob.ResultJson);
        }

        /// <summary>
        /// Sends <c>POST node/user/jobs</c> with a user session.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="token">The user session.</param>
        /// <param name="packageId">The script.</param>
        /// <param name="nodeJobTarget">The machine selection.</param>
        /// <param name="nodeId">The machine, for the target Node.</param>
        /// <param name="inputJson">The input.</param>
        /// <param name="requestId">The id of the request.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> PostJobAsync(NodeWebAPIHost nodeWebAPIHost, string token, Guid packageId, NodeJobTarget nodeJobTarget, Guid? nodeId, string inputJson, Guid requestId)
        {
            return await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/jobs", token, new NodeJobCreateRequest(packageId, nodeJobTarget, nodeId, inputJson, requestId));
        }

        /// <summary>
        /// Writes job rows straight to the table, past the limits of the insert, for the facts that need many of them.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="nodeUser">The account of the jobs.</param>
        /// <param name="packageId">The script.</param>
        /// <param name="nodeId">The machine the jobs name.</param>
        /// <param name="nodeJobStatus">The state of the jobs.</param>
        /// <param name="count">How many.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private static async Task InsertJobRowsAsync(NpgsqlConnection npgsqlConnection, NodeUser nodeUser, Guid packageId, Guid nodeId, NodeJobStatus nodeJobStatus, int count)
        {
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.job (id, user_id, email, package_id, target, node_id, created_by, input, status) SELECT gen_random_uuid(), {nodeUser.UserId}, '{nodeUser.Email}', '{packageId}', {(int)NodeJobTarget.Node}, '{nodeId}', {(int)NodeJobCreator.User}, '{{}}'::jsonb, {(int)nodeJobStatus} FROM generate_series(1, {count})");
        }
    }
}
