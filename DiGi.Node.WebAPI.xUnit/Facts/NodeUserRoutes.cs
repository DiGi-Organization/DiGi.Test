using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.PostgreSQL.Enums;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Npgsql;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves the table of 04 §6.1 on every <c>node/user/</c> route MVC finds in the controllers, so a new route cannot open unnoticed. A personal access token of every scope of <c>AccessTokenScope</c> is refused with 401 everywhere except the routes the table lists for <c>node.read</c>, which answer 200 to that one scope; no credential, a machine session and a job token are refused everywhere; and a <c>Bearer</c> user session alone, without cookie or relay, is accepted everywhere.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserRoutes_CredentialsPerScope()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            // The node.read rows of 04 §6.1, the only list of them; routes of later stages are listed too.
            HashSet<string> routes_NodeRead =
            [
                "GET node/user/nodes",
                "GET node/user/nodes/{id}/fit",
                "GET node/user/packages",
                "GET node/user/packages/{id}/fit",
                "GET node/user/jobs",
                "GET node/user/jobs/{id}",
                "GET node/user/events",
                "GET node/user/workflows/definitions",
                "GET node/user/workflows",
                "GET node/user/workflows/{id}",
                "GET node/user/setups",
            ];

            // The writes a node.run token may also call; it reads everything a node.read token reads.
            HashSet<string> routes_NodeRun =
            [
                "POST node/user/jobs",
                "POST node/user/jobs/{id}/cancel",
                "POST node/user/workflows",
                "POST node/user/workflows/{id}/cancel",
                "POST node/user/estimates",
            ];

            List<(string Method, string Route)> routes = [];
            foreach (ActionDescriptor actionDescriptor in nodeWebAPIHost.ActionDescriptors)
            {
                string? template = actionDescriptor.AttributeRouteInfo?.Template;
                if (template is null || !template.StartsWith("node/user/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                List<string> methods = [.. (actionDescriptor.ActionConstraints ?? []).OfType<HttpMethodActionConstraint>().SelectMany(x => x.HttpMethods)];
                Assert.True(methods.Count != 0, $"{actionDescriptor.DisplayName} takes every method.");

                // "{id:guid}" is written "{id}" in the table.
                string route = Regex.Replace(template, @":[^}]+\}", "}");
                routes.AddRange(methods.Select(x => (x, route)));
            }

            // The routes of stage 6 are there; without them the sweep would prove nothing.
            string[] routes_Required =
            [
                "GET node/user/nodes",
                "GET node/user/nodes/{id}/fit",
                "POST node/user/nodes/{id}/dispute/clear",
                "GET node/user/packages",
                "GET node/user/packages/{id}/fit",
                "GET node/user/jobs",
                "GET node/user/jobs/{id}",
                "POST node/user/jobs",
                "POST node/user/jobs/{id}/cancel",
                "POST node/user/jobs/{id}/rerun",
                "GET node/user/events",
                "GET node/user/events/summary",
                "POST node/user/events/read",
                "GET node/user/notifications/preferences",
                "POST node/user/notifications/preferences",
                "POST node/user/artifacts/uploads",
                "PUT node/user/artifacts/uploads/{uploadId}/parts/{number}",
                "POST node/user/artifacts/uploads/{uploadId}/commit",
                "GET node/user/artifacts/{sha256}",
                "POST node/user/artifacts/{sha256}/pin",
                "GET node/user/workflows/definitions",
                "GET node/user/workflows",
                "POST node/user/workflows",
                "POST node/user/estimates",
                "GET node/user/setups",
                "POST node/user/setups",
                "POST node/user/setups/{id}/update",
                "DELETE node/user/setups",
                "GET node/user/workflows/{id}",
                "GET node/user/workflows/{id}/map",
                "POST node/user/workflows/{id}/cancel",
                "POST node/user/jobs/{id}/approve",
                "POST node/user/jobs/{id}/deny",
                "POST node/user/workflows/{id}/approve",
                "POST node/user/workflows/{id}/deny",
                "GET node/user/ai/permissions",
                "POST node/user/ai/permissions",
                "POST node/user/ai/pause",
            ];
            Assert.Empty(routes_Required.Except(routes.Select(x => $"{x.Method} {x.Route}")));

            // Real things of the account, so that a route that accepts the caller answers 200 and not 404.
            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken_Node = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "RoutesFact", "1.0.0", null, null, null, null);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);
            Guid workflowId = Guid.NewGuid();
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.workflow (id, owner_user_id, owner_email, definition_hash, definition, target, status, created_by) VALUES ('{workflowId}', {nodeUser.UserId}, '{nodeUser.Email}', 'hash', '{{}}', 2, 3, 1)");

            string Path(string route)
            {
                string result = route.StartsWith("node/user/nodes/", StringComparison.Ordinal) ? route.Replace("{id}", nodeId.ToString())
                    : route.StartsWith("node/user/packages/", StringComparison.Ordinal) ? route.Replace("{id}", packageId.ToString())
                    : route.StartsWith("node/user/jobs/", StringComparison.Ordinal) ? route.Replace("{id}", jobId.ToString())
                    : route.StartsWith("node/user/workflows/", StringComparison.Ordinal) ? route.Replace("{id}", workflowId.ToString())
                    : route;

                // A parameter of a route the fact has no thing for gets an id nobody has.
                return Regex.Replace(result, @"\{[^}]+\}", Guid.NewGuid().ToString());
            }

            List<string> scopes = [.. typeof(DiGi.WebAPI.Constants.AccessTokenScope).GetFields(BindingFlags.Public | BindingFlags.Static).Where(x => x.IsLiteral).Select(x => (string)x.GetRawConstantValue()!)];
            Assert.Contains(DiGi.WebAPI.Constants.AccessTokenScope.NodeRead, scopes);
            Assert.True(scopes.Count >= 2, "The fact needs a second scope, to prove that another scope is refused.");

            List<(string Name, string? Token, bool Reads, bool Runs)> credentials =
            [
                .. scopes.Select(x => ($"token {x}", (string?)nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, x), x is DiGi.WebAPI.Constants.AccessTokenScope.NodeRead or DiGi.WebAPI.Constants.AccessTokenScope.NodeRun, x == DiGi.WebAPI.Constants.AccessTokenScope.NodeRun)),
                ("no credential", null, false, false),
                ("machine session", sessionToken_Node, false, false),
                ("job token", "digi_job_" + Guid.NewGuid().ToString("N"), false, false),
            ];

            // Refusals first: none of them may change anything.
            List<string> mismatches = [];
            foreach ((string method, string route) in routes)
            {
                foreach ((string name, string? token, bool reads, bool runs) in credentials)
                {
                    bool accepted = reads && routes_NodeRead.Contains($"{method} {route}");
                    using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), Path(route), token);

                    // A write of a token that can start runs is let in and then judged: here the body is empty, or the AI permissions want the user.
                    if (runs && routes_NodeRun.Contains($"{method} {route}"))
                    {
                        if (httpResponseMessage.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.OK || (int)httpResponseMessage.StatusCode >= 500)
                        {
                            mismatches.Add($"{method} {route} with {name}: {(int)httpResponseMessage.StatusCode}");
                        }
                    }
                    else if (httpResponseMessage.StatusCode != (accepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized))
                    {
                        mismatches.Add($"{method} {route} with {name}: {(int)httpResponseMessage.StatusCode}");
                    }
                }
            }

            // The session alone opens every route; reads go first, so no write has changed what they read.
            string sessionToken_User = SessionOf(nodeWebAPIHost, nodeUser);
            foreach ((string method, string route) in routes.OrderBy(x => x.Method == "GET" ? 0 : 1))
            {
                using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), Path(route), sessionToken_User);
                bool refused = httpResponseMessage.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || (int)httpResponseMessage.StatusCode >= 500;
                if (refused || (routes_NodeRead.Contains($"{method} {route}") && httpResponseMessage.StatusCode != HttpStatusCode.OK))
                {
                    mismatches.Add($"{method} {route} with the user session: {(int)httpResponseMessage.StatusCode}");
                }
            }

            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        }

        /// <summary>
        /// Proves the kill switch over every <c>node/user/</c> route at once (D36): with <c>Node.json</c> off each answers 503 <c>NodeServiceDisabled</c> and nothing is handed out or written, and switched on again the machine is <c>Available</c>, its heartbeat carries no code and the waiting job is claimed.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserRoutes_KillSwitchClosesEveryRoute()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, string sessionToken) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "KillSwitchFact", "1.0.0", null, null, null, null);
            Guid jobId = await InsertTestJobAsync(npgsqlConnection, nodeUser, packageId, nodeId);

            string count = "SELECT concat_ws(',', (SELECT count(*) FROM node.job), (SELECT count(*) FROM node.node), (SELECT count(*) FROM node.node_access), (SELECT count(*) FROM node.package), (SELECT count(*) FROM node.event), (SELECT count(*) FROM node.node WHERE revoked_at IS NOT NULL))";
            string? count_Before = await ScalarAsync(npgsqlConnection, count);

            List<(string Method, string Route)> routes = UserRoutes(nodeWebAPIHost);
            Assert.True(routes.Count >= 14, $"Only {routes.Count} user routes were found.");

            try
            {
                string path_Configuration = AlarmNodeConfigurationPath();
                await File.WriteAllTextAsync(path_Configuration, "{ \"Enabled\": false }");
                File.SetLastWriteTimeUtc(path_Configuration, DateTime.UtcNow.AddMinutes(Interlocked.Increment(ref alarmConfigurationSerial)));

                List<string> mismatches = [];
                foreach ((string method, string route) in routes)
                {
                    string path = route.StartsWith("node/user/nodes/", StringComparison.Ordinal) ? route.Replace("{id}", nodeId.ToString()) : route.Replace("{id}", jobId.ToString());
                    path = Regex.Replace(path, @"\{[^}]+\}", Guid.NewGuid().ToString());

                    // The routes that read their body before anything else get one that is valid.
                    DiGi.Core.Interfaces.ISerializableObject? serializableObject = $"{method} {route}" switch
                    {
                        "POST node/user/jobs" => new NodeJobCreateRequest(packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid()),
                        "POST node/user/workflows" => new NodeWorkflowCreateRequest("study", "1.0.0", "{}", NodeJobTarget.OwnNodes, null, Guid.NewGuid()),
                        "POST node/user/estimates" => new NodeEstimateRequest(null, "study", "1.0.0", "{}", NodeJobTarget.OwnNodes, null),
                        "POST node/user/events/read" => new NodeEventReadRequest([Guid.NewGuid()], null),
                        _ => null,
                    };

                    using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), path, token, serializableObject);
                    string text = await httpResponseMessage.Content.ReadAsStringAsync();
                    if (httpResponseMessage.StatusCode != HttpStatusCode.ServiceUnavailable || !text.Contains(DiGi.Node.Constants.NodeErrorCode.NodeServiceDisabled, StringComparison.Ordinal))
                    {
                        mismatches.Add($"{method} {route}: {(int)httpResponseMessage.StatusCode}");
                    }
                }

                Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));

                using HttpResponseMessage httpResponseMessage_Claim = await PostJsonAsync(nodeWebAPIHost, "node/jobs/claim", sessionToken, null);
                Assert.Equal(HttpStatusCode.NoContent, httpResponseMessage_Claim.StatusCode);
                Assert.Equal(count_Before, await ScalarAsync(npgsqlConnection, count));
            }
            finally
            {
                await RestoreAlarmNodeConfigurationAsync();
            }

            Assert.Null((await HeartbeatAsync(nodeWebAPIHost, sessionToken, "0.1.0")).Code);

            // Switching on starts the grace again: the machine is checked until its next heartbeat.
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);
            using HttpResponseMessage httpResponseMessage_Nodes = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/nodes", token);
            Assert.Equal(NodeStatus.Available, Assert.Single((await ReadAsync<NodeOverviewsResult>(httpResponseMessage_Nodes)).NodeOverviews!).Status);
            Assert.Equal(jobId, (await ClaimAsync(nodeWebAPIHost, sessionToken)).JobId);
        }

        /// <summary>
        /// Proves on every <c>node/user/</c> route that an account that cannot be read answers 503 <c>DatabaseUnavailable</c> with <c>Retry-After</c>, never the 401 the web pages take for a spent session, and that an account that does not exist still answers 401 (DiGi-Organization/DiGi.Node#33).
        /// <para>Needs no database: both refusals come before any read of it.</para>
        /// </summary>
        [MediumFact]
        public async Task NodeUserRoutes_UnreadableAccountIsNotAMissingOne()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string token = SessionOf(nodeWebAPIHost, nodeUser);

            List<(string Method, string Route)> routes = UserRoutes(nodeWebAPIHost);
            Assert.True(routes.Count >= 14, $"Only {routes.Count} user routes were found.");

            List<string> mismatches = [];
            foreach (bool isUnreadable in new bool[] { true, false })
            {
                // First the read fails, then it is made and finds no account.
                nodeWebAPIHost.UserDirectory.IsUnreadable = isUnreadable;
                if (!isUnreadable)
                {
                    nodeWebAPIHost.UserDirectory.RemoveUser(nodeUser.UserId);
                }

                foreach ((string method, string route) in routes)
                {
                    // The routes that read their body before anything else get one that is valid.
                    DiGi.Core.Interfaces.ISerializableObject? serializableObject = $"{method} {route}" switch
                    {
                        "POST node/user/jobs" => new NodeJobCreateRequest(Guid.NewGuid(), NodeJobTarget.Node, Guid.NewGuid(), "{}", Guid.NewGuid()),
                        "POST node/user/workflows" => new NodeWorkflowCreateRequest("study", "1.0.0", "{}", NodeJobTarget.OwnNodes, null, Guid.NewGuid()),
                        "POST node/user/estimates" => new NodeEstimateRequest(null, "study", "1.0.0", "{}", NodeJobTarget.OwnNodes, null),
                        "POST node/user/events/read" => new NodeEventReadRequest([Guid.NewGuid()], null),
                        _ => null,
                    };

                    using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), Regex.Replace(route, @"\{[^}]+\}", Guid.NewGuid().ToString()), token, serializableObject);
                    string text = await httpResponseMessage.Content.ReadAsStringAsync();
                    bool expected = isUnreadable
                        ? httpResponseMessage.StatusCode == HttpStatusCode.ServiceUnavailable && text.Contains(DiGi.Node.Constants.NodeErrorCode.DatabaseUnavailable, StringComparison.Ordinal) && httpResponseMessage.Headers.RetryAfter is not null
                        : httpResponseMessage.StatusCode == HttpStatusCode.Unauthorized;
                    if (!expected)
                    {
                        mismatches.Add($"{method} {route}, {(isUnreadable ? "unreadable" : "missing")}: {(int)httpResponseMessage.StatusCode}");
                    }
                }
            }

            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        }

        /// <summary>
        /// Lists every route under <c>node/user/</c> that MVC finds in the controllers, one entry per method, with route constraints left out.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <returns>The methods and routes.</returns>
        private static List<(string Method, string Route)> UserRoutes(NodeWebAPIHost nodeWebAPIHost)
        {
            List<(string Method, string Route)> result = [];
            foreach (ActionDescriptor actionDescriptor in nodeWebAPIHost.ActionDescriptors)
            {
                string? template = actionDescriptor.AttributeRouteInfo?.Template;
                if (template is null || !template.StartsWith("node/user/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string route = Regex.Replace(template, @":[^}]+\}", "}");
                result.AddRange((actionDescriptor.ActionConstraints ?? []).OfType<HttpMethodActionConstraint>().SelectMany(x => x.HttpMethods).Select(x => (x, route)));
            }

            return result;
        }

        /// <summary>
        /// Mints a fresh user session of an account.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="nodeUser">The account.</param>
        /// <returns>The session token.</returns>
        private static string SessionOf(NodeWebAPIHost nodeWebAPIHost, NodeUser nodeUser)
        {
            return TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, DateTimeOffset.UtcNow)!;
        }

        /// <summary>
        /// Sends one request of a user route with a <c>Bearer</c> credential and nothing else; every method but GET carries a JSON body.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="httpMethod">The method.</param>
        /// <param name="route">The route to call.</param>
        /// <param name="token">The credential, or null for none.</param>
        /// <param name="serializableObject">The body, or null for an empty object.</param>
        /// <param name="subject">The value of the subject header, or null for no header.</param>
        /// <returns>The answer, which the caller holds in a using block.</returns>
        private static async Task<HttpResponseMessage> SendUserAsync(NodeWebAPIHost nodeWebAPIHost, HttpMethod httpMethod, string route, string? token, DiGi.Core.Interfaces.ISerializableObject? serializableObject = null, string? subject = null)
        {
            using HttpRequestMessage httpRequestMessage = new(httpMethod, route);
            if (httpMethod != HttpMethod.Get)
            {
                httpRequestMessage.Content = serializableObject is null ? new StringContent("{}", System.Text.Encoding.UTF8, "application/json") : Json(serializableObject);
            }

            if (token is not null)
            {
                httpRequestMessage.Headers.Authorization = new("Bearer", token);
            }

            if (subject is not null)
            {
                httpRequestMessage.Headers.Add(DiGi.Node.Constants.HeaderName.Subject, subject);
            }

            return await nodeWebAPIHost.HttpClient.SendAsync(httpRequestMessage);
        }

        /// <summary>
        /// Reads the one object of an answer; the answer must have the given status.
        /// </summary>
        /// <typeparam name="T">The type of the object.</typeparam>
        /// <param name="httpResponseMessage">The answer.</param>
        /// <param name="httpStatusCode">The status the answer must have.</param>
        /// <returns>The object.</returns>
        private static async Task<T> ReadAsync<T>(HttpResponseMessage httpResponseMessage, HttpStatusCode httpStatusCode = HttpStatusCode.OK) where T : DiGi.Core.Interfaces.ISerializableObject
        {
            string text = await httpResponseMessage.Content.ReadAsStringAsync();
            Assert.True(httpResponseMessage.StatusCode == httpStatusCode, $"{(int)httpResponseMessage.StatusCode} instead of {(int)httpStatusCode}: {text}");
            List<T>? result = Core.Convert.ToDiGi<T>(text);
            Assert.NotNull(result);
            return result![0];
        }

        /// <summary>
        /// Adds a package for the user-route facts: a task with a memory limit of 256 MiB; a system package, or a user package when an owner is given.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="name">The name of the script.</param>
        /// <param name="version">The version of the script.</param>
        /// <param name="parametersJson">The parameter schema, or null.</param>
        /// <param name="capability">The one capability the script asks for, or null.</param>
        /// <param name="packageRequirements">The requirements, or null.</param>
        /// <param name="nodeUser">The owner of a user package, or null for a system package.</param>
        /// <returns>The id of the package.</returns>
        private static async Task<Guid> InsertUserRoutePackageAsync(NpgsqlConnection npgsqlConnection, string name, string version, string? parametersJson, string? capability, PackageRequirements? packageRequirements, NodeUser? nodeUser)
        {
            Guid packageId = Guid.NewGuid();
            byte[] content = packageId.ToByteArray();
            string[]? capabilities = capability is null ? null : [capability];
            PackageManifest packageManifest = new(name, version, nodeUser is null ? PackageTrust.System : PackageTrust.User, PackageKind.Task, 1, null, null, null, capabilities, NodeSandboxMode.Undefined, parametersJson, null, null, packageRequirements, null, new PackageLimits(null, 256, null, null));
            NodeInsertOutcome nodeInsertOutcome = await DiGi.Node.PostgreSQL.Modify.InsertNodePackageAsync(
                npgsqlConnection,
                packageId,
                packageManifest,
                System.Convert.ToHexStringLower(SHA256.HashData(content)),
                [1],
                NodeSignatureAlgorithm.EcdsaP256Sha256,
                content,
                null,
                nodeUser,
                NodePackageCreator.Pipeline,
                null);
            Assert.Equal(NodeInsertOutcome.Inserted, nodeInsertOutcome);
            return packageId;
        }

        /// <summary>
        /// Pairs a machine of the account and sends the heartbeat that makes it claim-ready and available.
        /// </summary>
        /// <param name="nodeWebAPIHost">The running host.</param>
        /// <param name="nodeUser">The owner.</param>
        /// <returns>The machine and its session.</returns>
        private static async Task<(Guid NodeId, string SessionToken)> PairClaimableMachineAsync(NodeWebAPIHost nodeWebAPIHost, NodeUser nodeUser)
        {
            using ECDsa eCDsa = NewNodeKey();
            Guid nodeId = await PairMachineAsync(nodeWebAPIHost, nodeUser, "Laptop", eCDsa);
            string sessionToken = await SessionTokenAsync(nodeWebAPIHost, nodeId, eCDsa);
            await MakeMachineClaimableAsync(nodeWebAPIHost, sessionToken, 26100);
            return (nodeId, sessionToken);
        }

        /// <summary>
        /// Makes a machine and every grant on it older than the 24 hours a wider target asks for.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="nodeId">The machine.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private static async Task AgeMachineAsync(NpgsqlConnection npgsqlConnection, Guid nodeId)
        {
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET created_at = created_at - interval '25 hours' WHERE id = '{nodeId}'");
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node_access SET accepted_at = accepted_at - interval '25 hours' WHERE node_id = '{nodeId}'");
        }

        /// <summary>
        /// Gives an account a member grant on a machine of another one, old enough and approved at the machine, the way sharing will store it.
        /// </summary>
        /// <param name="npgsqlConnection">The open connection.</param>
        /// <param name="nodeId">The machine.</param>
        /// <param name="nodeUser">The member.</param>
        /// <param name="allowUserPackages">Whether the member's own scripts may run on it.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        private static async Task ShareMachineAsync(NpgsqlConnection npgsqlConnection, Guid nodeId, NodeUser nodeUser, bool allowUserPackages)
        {
            await ExecuteAsync(npgsqlConnection, $"INSERT INTO node.node_access (id, node_id, user_id, email, role, allow_user_packages, approved_at_node, accepted_at) VALUES ('{Guid.NewGuid()}', '{nodeId}', {nodeUser.UserId}, '{nodeUser.Email}', {(int)NodeAccessRole.Member}, {(allowUserPackages ? "true" : "false")}, now(), now() - interval '25 hours')");
            await ExecuteAsync(npgsqlConnection, $"UPDATE node.node SET accept_shared_jobs = true, created_at = created_at - interval '25 hours' WHERE id = '{nodeId}'");
        }
    }
}
