using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves <c>GET node/user/nodes</c> (04 §6): the owner gets the machine with its status, live load and default choice, and a member of the shared machine gets the status and the hardware but none of what 15 §7 hides - the Windows machine name and version, the accounts, the live load and the dates. Both get the number of running jobs and the threads and memory they reserve. An account without machines gets an empty list.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserMachinesController_List()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser_Owner = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Member = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_None = nodeWebAPIHost.UserDirectory.CreateUser();
            Guid nodeId = await PairDescribedMachineAsync(nodeWebAPIHost, nodeUser_Owner);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node_access SET is_default = true WHERE node_id = '{nodeId}'");
            await ShareMachineAsync(npgsqlConnection, nodeId, nodeUser_Member, false);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET last_ip_country = 'PL' WHERE id = '{nodeId}'");

            using HttpResponseMessage httpResponseMessage_Owner = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/nodes", SessionOf(nodeWebAPIHost, nodeUser_Owner));
            NodeOverview nodeOverview_Owner = Assert.Single((await ReadAsync<NodeOverviewsResult>(httpResponseMessage_Owner)).NodeOverviews!);
            Assert.Equal((NodeStatus.Available, NodeAccessRole.Owner, true, NodeLoadLevel.Low), (nodeOverview_Owner.Status, nodeOverview_Owner.Role, nodeOverview_Owner.IsDefault, nodeOverview_Owner.LoadLevel));
            Node.Classes.Node node_Owner = nodeOverview_Owner.Node!;
            Assert.Equal((nodeId, "SECRET-PC", "Studio", 42, 2048), (node_Owner.Id, node_Owner.MachineName, node_Owner.DisplayName, node_Owner.CpuPercent!.Value, node_Owner.AvailableMemoryMiB!.Value));
            Assert.Equal("10.0.26100", node_Owner.Specification!.OsVersion);

            using HttpResponseMessage httpResponseMessage_Member = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/nodes", SessionOf(nodeWebAPIHost, nodeUser_Member));
            string text_Member = await httpResponseMessage_Member.Content.ReadAsStringAsync();
            NodeOverview nodeOverview_Member = Assert.Single((await ReadAsync<NodeOverviewsResult>(httpResponseMessage_Member)).NodeOverviews!);
            Assert.Equal((NodeStatus.Available, NodeAccessRole.Member, false, NodeLoadLevel.Undefined), (nodeOverview_Member.Status, nodeOverview_Member.Role, nodeOverview_Member.IsDefault, nodeOverview_Member.LoadLevel));
            Node.Classes.Node node_Member = nodeOverview_Member.Node!;
            Assert.Equal((nodeId, "Studio", "0.1.0", 16384), (node_Member.Id, node_Member.DisplayName, node_Member.AppVersion, node_Member.Specification!.MemoryMiB!.Value));
            Assert.Null(node_Member.MachineName);
            Assert.Null(node_Member.Email);
            Assert.Equal(0, node_Member.UserId);
            Assert.Null(node_Member.CpuPercent);
            Assert.Null(node_Member.AvailableMemoryMiB);
            Assert.Null(node_Member.Specification.OsVersion);
            Assert.Null(node_Member.Specification.OsBuild);
            Assert.Null(node_Member.Specification.OsUpdatedAt);
            Assert.Null(node_Member.SandboxOk);
            Assert.Null(node_Member.CreatedAt);
            Assert.Null(node_Member.LastSeenAt);
            foreach (string hidden in new[] { "SECRET-PC", "10.0.26100", nodeUser_Owner.Email!, "\"PL\"" })
            {
                Assert.DoesNotContain(hidden, text_Member);
            }

            // A running job: the owner and the member get how many run and what they reserve, and nothing that names the job. The machine stays
            // Available while it says it is idle, and is Busy once it says it takes nothing more.
            Assert.Equal(((int?)0, (int?)0, (int?)0), (nodeOverview_Owner.RunningJobCount, nodeOverview_Owner.ReservedThreads, nodeOverview_Owner.ReservedMemoryMiB));
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "Overview fact", "1.0.0", null, null, null, null);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser_Owner, packageId, nodeId);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.job SET status = {(int)NodeJobStatus.Running}, claimed_node_id = '{nodeId}', claim_id = gen_random_uuid(), claimed_at = now(), reserved_threads = 3, reserved_memory_mib = 1024 WHERE id = '{jobId}'");

            foreach ((NodeState nodeState, NodeStatus nodeStatus) in new[] { (NodeState.Idle, NodeStatus.Available), (NodeState.Busy, NodeStatus.Busy) })
            {
                await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET state = {(int)nodeState} WHERE id = '{nodeId}'");

                foreach (NodeUser nodeUser in new[] { nodeUser_Owner, nodeUser_Member })
                {
                    using HttpResponseMessage httpResponseMessage_Running = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/nodes", SessionOf(nodeWebAPIHost, nodeUser));
                    string text_Running = await httpResponseMessage_Running.Content.ReadAsStringAsync();
                    NodeOverview nodeOverview_Running = Assert.Single((await ReadAsync<NodeOverviewsResult>(httpResponseMessage_Running)).NodeOverviews!);
                    Assert.Equal((nodeStatus, (int?)1, (int?)3, (int?)1024), (nodeOverview_Running.Status, nodeOverview_Running.RunningJobCount, nodeOverview_Running.ReservedThreads, nodeOverview_Running.ReservedMemoryMiB));
                    Assert.DoesNotContain(jobId.ToString(), text_Running);
                }
            }

            using HttpResponseMessage httpResponseMessage_None = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/nodes", SessionOf(nodeWebAPIHost, nodeUser_None));
            Assert.Empty((await ReadAsync<NodeOverviewsResult>(httpResponseMessage_None)).NodeOverviews ?? []);
        }

        /// <summary>
        /// Proves <c>GET node/user/nodes/{id}/fit</c> (04 §6): every script the caller can run with its verdict and reasons, without disabled versions and other accounts' scripts; a member is not offered what the grant does not allow; a machine without a grant answers 404.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserMachinesController_Fit()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser_Owner = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Member = nodeWebAPIHost.UserDirectory.CreateUser();
            Guid nodeId = await PairDescribedMachineAsync(nodeWebAPIHost, nodeUser_Owner);
            await ShareMachineAsync(npgsqlConnection, nodeId, nodeUser_Member, false);

            PackageRequirements packageRequirements_Heavy = new(new MachineRequirement(null, 999999, null, null, null, null, null, null), null);
            PackageRequirements packageRequirements_Wanting = new(null, new MachineRequirement(null, 999999, null, null, null, null, null, null));
            Guid packageId_Light = await InsertUserRoutePackageAsync(npgsqlConnection, "Light", "1.0.0", null, null, null, null);
            Guid packageId_Heavy = await InsertUserRoutePackageAsync(npgsqlConnection, "Heavy", "1.0.0", null, null, packageRequirements_Heavy, null);
            Guid packageId_Wanting = await InsertUserRoutePackageAsync(npgsqlConnection, "Wanting", "1.0.0", null, null, packageRequirements_Wanting, null);
            Guid packageId_Files = await InsertUserRoutePackageAsync(npgsqlConnection, "Files", "1.0.0", null, DiGi.Node.Constants.Capability.FilesReadUserPicked, null, null);
            Guid packageId_Own = await InsertUserRoutePackageAsync(npgsqlConnection, "MemberOwn", "1.0.0", null, null, null, nodeUser_Member);
            Guid packageId_Disabled = await InsertUserRoutePackageAsync(npgsqlConnection, "Disabled", "1.0.0", null, null, null, null);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET disabled_at = now() WHERE id = '{packageId_Disabled}'");

            async Task<Dictionary<Guid, NodePackageFit>> FitsAsync(NodeUser nodeUser)
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/nodes/{nodeId}/fit", SessionOf(nodeWebAPIHost, nodeUser));
                return (await ReadAsync<NodePackageFitsResult>(httpResponseMessage)).NodePackageFits!.ToDictionary(x => x.PackageId);
            }

            Dictionary<Guid, NodePackageFit> nodePackageFits = await FitsAsync(nodeUser_Owner);
            Assert.Equal(new[] { packageId_Light, packageId_Heavy, packageId_Wanting, packageId_Files }.Order(), nodePackageFits.Keys.Order());
            Assert.Equal(
                (NodeFit.Fits, NodeFit.DoesNotFit, NodeFit.BelowRecommended, NodeFit.Fits),
                (nodePackageFits[packageId_Light].Fit!.NodeFit, nodePackageFits[packageId_Heavy].Fit!.NodeFit, nodePackageFits[packageId_Wanting].Fit!.NodeFit, nodePackageFits[packageId_Files].Fit!.NodeFit));
            Assert.Contains("Not enough memory", Assert.Single(nodePackageFits[packageId_Heavy].Fit!.NodeFitItems!).Message);
            Assert.Equal(("Light", "1.0.0"), (nodePackageFits[packageId_Light].Name, nodePackageFits[packageId_Light].Version));

            // The member: no picked files, and the own script only with the owner's consent.
            Assert.Equal(new[] { packageId_Light, packageId_Heavy, packageId_Wanting }.Order(), (await FitsAsync(nodeUser_Member)).Keys.Order());
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node_access SET allow_user_packages = true WHERE user_id = {nodeUser_Member.UserId}");
            Assert.Equal(new[] { packageId_Light, packageId_Heavy, packageId_Wanting, packageId_Own }.Order(), (await FitsAsync(nodeUser_Member)).Keys.Order());

            NodeUser nodeUser_None = nodeWebAPIHost.UserDirectory.CreateUser();
            using HttpResponseMessage httpResponseMessage_Other = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/nodes/{nodeId}/fit", SessionOf(nodeWebAPIHost, nodeUser_None));
            using HttpResponseMessage httpResponseMessage_Missing = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/nodes/{Guid.NewGuid()}/fit", SessionOf(nodeWebAPIHost, nodeUser_Owner));
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (httpResponseMessage_Other.StatusCode, httpResponseMessage_Missing.StatusCode));
        }

        /// <summary>
        /// Proves <c>GET node/user/packages</c> and <c>GET node/user/packages/{id}/fit</c> (04 §6): the list holds the system scripts and the caller's own without disabled versions; the fit lists the caller's machines with the ones that fit first, a member sees a shared machine under its given name only, and a script the caller cannot run answers 404.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserPackagesController_ListAndFit()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            NodeUser nodeUser_Other = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);

            // The machine that reports no memory is paired first, so the order of the answer is not the order of pairing.
            (Guid nodeId_Small, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid nodeId_Large = await PairDescribedMachineAsync(nodeWebAPIHost, nodeUser);
            Guid nodeId_Shared = await PairDescribedMachineAsync(nodeWebAPIHost, nodeUser_Other);
            await ShareMachineAsync(npgsqlConnection, nodeId_Shared, nodeUser, false);

            string parametersJson = "{\"type\":\"object\"}";
            PackageRequirements packageRequirements = new(new MachineRequirement(null, 8192, null, null, null, null, null, null), null);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "Listed", "1.0.0", parametersJson, null, packageRequirements, null);
            Guid packageId_Own = await InsertUserRoutePackageAsync(npgsqlConnection, "Own", "1.0.0", null, null, null, nodeUser);
            Guid packageId_Other = await InsertUserRoutePackageAsync(npgsqlConnection, "Foreign", "1.0.0", null, null, null, nodeUser_Other);
            Guid packageId_Disabled = await InsertUserRoutePackageAsync(npgsqlConnection, "Withdrawn", "1.0.0", null, null, null, null);
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.package SET disabled_at = now() WHERE id = '{packageId_Disabled}'");

            using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/packages", token);
            List<NodePackage> nodePackages = (await ReadAsync<NodePackagesResult>(httpResponseMessage)).NodePackages!;
            Assert.Equal(new[] { packageId, packageId_Own }.Order(), nodePackages.Select(x => x.Id).Order());
            PackageManifest packageManifest = nodePackages.First(x => x.Id == packageId).Manifest!;
            Assert.Equal((8192, "object"), (packageManifest.Requirements!.Minimum!.MemoryMiB!.Value, System.Text.Json.Nodes.JsonNode.Parse(packageManifest.ParametersJson!)!["type"]!.GetValue<string>()));

            async Task<List<NodeMachineFit>> FitsAsync()
            {
                using HttpResponseMessage httpResponseMessage_Fit = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/packages/{packageId}/fit", token);
                return (await ReadAsync<NodeMachineFitsResult>(httpResponseMessage_Fit)).NodeMachineFits!;
            }

            List<NodeMachineFit> nodeMachineFits = await FitsAsync();
            Assert.Equal([nodeId_Large, nodeId_Shared, nodeId_Small], nodeMachineFits.Select(x => x.NodeId));
            Assert.Equal([NodeFit.Fits, NodeFit.Fits, NodeFit.DoesNotFit], nodeMachineFits.Select(x => x.Fit!.NodeFit));
            Assert.All(nodeMachineFits, x => Assert.Equal((NodeStatus.Available, "Studio"), (x.Status, x.Name)));

            // Without a given name the owner sees the Windows name and a member none.
            await ExecuteAsync(npgsqlConnection, "UPDATE node.node SET display_name = NULL");
            Dictionary<Guid, string?> names = (await FitsAsync()).ToDictionary(x => x.NodeId, x => x.Name);
            Assert.Equal(("SECRET-PC", null), (names[nodeId_Large], names[nodeId_Shared]));

            using HttpResponseMessage httpResponseMessage_Foreign = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/packages/{packageId_Other}/fit", token);
            using HttpResponseMessage httpResponseMessage_Disabled = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/packages/{packageId_Disabled}/fit", token);
            using HttpResponseMessage httpResponseMessage_Missing = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/packages/{Guid.NewGuid()}/fit", token);
            Assert.Equal(
                (HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound),
                (httpResponseMessage_Foreign.StatusCode, httpResponseMessage_Disabled.StatusCode, httpResponseMessage_Missing.StatusCode));
        }

        /// <summary>
        /// Pairs a machine named <c>SECRET-PC</c> and sends a full heartbeat of it: the given name <c>Studio</c>, 16 GiB of memory, the Windows version and the live load.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="nodeUser">The owner.</param>
        /// <returns>The machine.</returns>
        private static async Task<Guid> PairDescribedMachineAsync(NodeWebAPIHost nodeWebAPIHost, NodeUser nodeUser)
        {
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "SECRET-PC", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);

            NodeSpecification nodeSpecification = new(new CpuSpecification("Fact CPU", 4, 8, 3000), 16384, null, 100, "10.0.26100", 26100, DateTimeOffset.UtcNow, "10.0.1", false, null);
            NodeHeartbeatRequest nodeHeartbeatRequest = new("0.1.0", null, null, 1, null, "Studio", NodeState.Idle, NodeBusyReason.Undefined, true, null, new NodeBudget(4, 4096, 10, 0), 2048, 42, null, nodeSpecification, false, 1000, 25, null);
            using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/heartbeat?wait=0", sessionToken, nodeHeartbeatRequest);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            return nodeId;
        }
    }
}
