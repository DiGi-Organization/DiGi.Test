using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.WebAPI.Classes;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    // The machine list and the clearing of a dispute for the operator (04, operator routes, D92).
    public partial class Facts
    {
        // The evidence a server check would store (07 §6): the buildings that differed, both values and the tolerance.
        private const string AdminDisputeEvidence = "{\"Tolerance\":0.5,\"Buildings\":[{\"Id\":\"building-7\",\"NodeValue\":1250.5,\"ServerValue\":990.25}]}";

        /// <summary>
        /// Proves the machine list of the operator: every machine that was not removed with its name (the display name before the machine name), its owners, its status, the tray version, the time it was last heard from, and the dispute mark with its evidence; a machine without a mark has none, and a removed machine is not listed.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminNodesController_Get_ListsMachinesWithDisputeEvidence()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser_1 = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_2 = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa_1 = NewNodeKey();
            using ECDsa eCDsa_2 = NewNodeKey();
            using ECDsa eCDsa_3 = NewNodeKey();
            Guid nodeId_1 = await PairMachineAsync(nodeWebAPIHost, nodeUser_1, "Laptop", eCDsa_1);
            Guid nodeId_2 = await PairMachineAsync(nodeWebAPIHost, nodeUser_2, "Workstation", eCDsa_2);
            Guid nodeId_3 = await PairMachineAsync(nodeWebAPIHost, nodeUser_2, "Old", eCDsa_3);
            string sessionToken_1 = await SessionTokenAsync(nodeWebAPIHost, nodeId_1, eCDsa_1);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken_1, 26100);

            Guid jobId = Guid.NewGuid();
            await MarkDisputedAsync(npgsqlConnection, nodeId_1, jobId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET revoked_at = now() WHERE id = '{nodeId_3}'");

            using HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, "node/admin/nodes", key, null);
            string text = await httpResponseMessage.Content.ReadAsStringAsync();
            Assert.True(httpResponseMessage.StatusCode == HttpStatusCode.OK, $"{(int)httpResponseMessage.StatusCode}: {text}");

            NodeAdminNodesResult? nodeAdminNodesResult = Core.Convert.ToDiGi<NodeAdminNodesResult>(text)?.FirstOrDefault();
            List<NodeAdminNode>? nodeAdminNodes = nodeAdminNodesResult?.NodeAdminNodes;
            Assert.NotNull(nodeAdminNodes);
            Assert.Equal([nodeId_1, nodeId_2], nodeAdminNodes!.Select(x => x.Id));

            NodeAdminNode nodeAdminNode_Disputed = nodeAdminNodes![0];
            Assert.Equal("Studio", nodeAdminNode_Disputed.Name);
            NodeUser nodeUser_Owner = Assert.Single(nodeAdminNode_Disputed.Owners ?? []);
            Assert.Equal(nodeUser_1.UserId, nodeUser_Owner.UserId);
            Assert.Equal(nodeUser_1.Email, nodeUser_Owner.Email);
            Assert.NotEqual(NodeStatus.Undefined, nodeAdminNode_Disputed.Status);
            Assert.Equal("0.1.0", nodeAdminNode_Disputed.AppVersion);
            Assert.NotNull(nodeAdminNode_Disputed.LastSeenAt);
            Assert.NotNull(nodeAdminNode_Disputed.DisputedAt);
            Assert.Equal(jobId, nodeAdminNode_Disputed.DisputedJobId);
            JsonNode? jsonNode_Evidence = JsonNode.Parse(nodeAdminNode_Disputed.DisputeEvidenceJson!);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(AdminDisputeEvidence), jsonNode_Evidence), nodeAdminNode_Disputed.DisputeEvidenceJson);

            NodeAdminNode nodeAdminNode_Clean = nodeAdminNodes[1];
            Assert.Equal("Workstation", nodeAdminNode_Clean.Name);
            Assert.Equal(nodeUser_2.UserId, Assert.Single(nodeAdminNode_Clean.Owners ?? []).UserId);
            Assert.Null(nodeAdminNode_Clean.DisputedAt);
            Assert.Null(nodeAdminNode_Clean.DisputedJobId);
            Assert.Null(nodeAdminNode_Clean.DisputeEvidenceJson);
        }

        /// <summary>
        /// Proves the clearing of a dispute by the operator: it clears the third mark within 30 days as it clears the first, removes the evidence, tells every owner once per cleared mark, and does nothing and tells nobody for a machine without a mark; an unknown or removed machine answers 404, and a request that is refused leaves the mark.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeAdminNodesController_ClearDispute_ClearsEveryMarkAndTellsOwners()
        {
            string key = $"operator-{Guid.NewGuid():N}";
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync(new NodeAdminConfiguration(true, key));
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser_1 = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_2 = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser_1, "Laptop", eCDsa);
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.node_access (id, node_id, user_id, email, role, accepted_at) VALUES ('{Guid.NewGuid()}', '{nodeId}', {nodeUser_2.UserId}, '{nodeUser_2.Email}', {(int)NodeAccessRole.Owner}, now())");

            string route = $"node/admin/nodes/{nodeId}/dispute/clear";
            string command_Marked = $"SELECT count(*) FROM node.node WHERE id = '{nodeId}' AND (disputed_at IS NOT NULL OR disputed_job_id IS NOT NULL OR disputed_evidence IS NOT NULL)";
            string command_Events = $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.NodeDisputeCleared}";

            await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());

            using (HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, route, null, "{\"Reason\":\"No key.\"}", SessionOf(nodeWebAPIHost, nodeUser_1)))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage.StatusCode);
            }

            using (HttpResponseMessage httpResponseMessage = await SendOperatorAsync(nodeWebAPIHost, route, key, "{}"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage.StatusCode);
            }

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, command_Marked));
            Assert.Equal("0", await ScalarAsync(npgsqlConnection, command_Events));

            // Three marks within 30 days: only the operator can clear the third one, and does so like the first.
            for (int i = 0; i < 3; i++)
            {
                await MarkDisputedAsync(npgsqlConnection, nodeId, Guid.NewGuid());
                using HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, route, key, "The check was wrong.");
                Assert.Equal((1, 0), await OperatorCountsAsync(httpResponseMessage));
                Assert.Equal("0", await ScalarAsync(npgsqlConnection, command_Marked));
            }

            Assert.Equal("6", await ScalarAsync(npgsqlConnection, command_Events));
            foreach (NodeUser nodeUser in new[] { nodeUser_1, nodeUser_2 })
            {
                Assert.Equal("3", await ScalarAsync(npgsqlConnection, $"{command_Events} AND recipient_user_id = {nodeUser.UserId} AND actor = {(int)NodeEventActor.Operator} AND node_id = '{nodeId}' AND data ->> 'machineName' = 'Laptop'"));
            }

            using (HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, route, key, "Cleared again."))
            {
                Assert.Equal((0, 0), await OperatorCountsAsync(httpResponseMessage));
            }

            Assert.Equal("6", await ScalarAsync(npgsqlConnection, command_Events));

            using (HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, $"node/admin/nodes/{Guid.NewGuid()}/dispute/clear", key, "No such machine."))
            {
                Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
            }

            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET revoked_at = now() WHERE id = '{nodeId}'");
            using (HttpResponseMessage httpResponseMessage = await SendOperatorReasonAsync(nodeWebAPIHost, route, key, "A removed machine."))
            {
                Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage.StatusCode);
            }
        }

        /// <summary>
        /// Marks a machine as disputed, with evidence, as the check of the server will.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="nodeId">The machine.</param>
        /// <param name="jobId">The job whose result was disputed.</param>
        /// <returns>The task.</returns>
        private static async Task MarkDisputedAsync(NpgsqlConnection npgsqlConnection, Guid nodeId, Guid jobId)
        {
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET disputed_at = now(), disputed_job_id = '{jobId}', disputed_evidence = '{AdminDisputeEvidence}' WHERE id = '{nodeId}'");
        }
    }
}
