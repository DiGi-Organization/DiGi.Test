using DiGi.Node.Classes;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Abstractions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Proves 07 §9 on every route of a machine MVC finds in the controllers: a user session, a personal access token of every scope, a job token and no credential are refused with 401. A route outside <c>node/user/</c> and <c>node/admin/</c> that is not listed here as open without a session counts as a route of a machine, so a new one cannot open unnoticed.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeMachineRoutes_NoOtherCredential()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            // Open without a session: they start one or a pairing, carry their own signature of the machine key, or are public.
            HashSet<string> routes_WithoutSession =
            [
                "POST node/pairings",
                "POST node/pairings/token",
                "POST node/session/challenge",
                "POST node/session",
                "POST node/nodes/self/remove",
                "GET node/releases/current",
                "GET node/releases/keys",
                "GET node/releases/{fileName}",
            ];

            List<(string Method, string Route)> routes = [];
            foreach (ActionDescriptor actionDescriptor in nodeWebAPIHost.ActionDescriptors)
            {
                string? template = actionDescriptor.AttributeRouteInfo?.Template;
                if (template is null
                    || !template.StartsWith("node/", StringComparison.OrdinalIgnoreCase)
                    || template.StartsWith("node/user/", StringComparison.OrdinalIgnoreCase)
                    || template.StartsWith("node/admin", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string route = Regex.Replace(template, @":[^}]+\}", "}");
                routes.AddRange((actionDescriptor.ActionConstraints ?? []).OfType<HttpMethodActionConstraint>().SelectMany(x => x.HttpMethods).Select(x => (x, route)));
            }

            routes.RemoveAll(x => routes_WithoutSession.Contains($"{x.Method} {x.Route}"));
            Assert.Contains(("POST", "node/heartbeat"), routes);
            Assert.Contains(("POST", "node/jobs/claim"), routes);
            Assert.Contains(("GET", "node/packages/{sha256}"), routes);

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();

            List<(string Name, string? Token)> credentials =
            [
                ("user session", SessionOf(nodeWebAPIHost, nodeUser)),
                ($"token {DiGi.WebAPI.Constants.AccessTokenScope.NodeRead}", nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRead)),
                ("job token", "digi_job_" + Guid.NewGuid().ToString("N")),
                ("unknown machine session", "digi_node_" + Guid.NewGuid().ToString("N")),
                ("no credential", null),
            ];

            List<string> mismatches = [];
            foreach ((string method, string route) in routes)
            {
                string path = Regex.Replace(route, @"\{[^}]+\}", Guid.NewGuid().ToString());
                foreach ((string name, string? token) in credentials)
                {
                    using HttpResponseMessage httpResponseMessage = await SendUserAsync(nodeWebAPIHost, new HttpMethod(method), path, token);
                    if (httpResponseMessage.StatusCode != HttpStatusCode.Unauthorized)
                    {
                        mismatches.Add($"{method} {route} with {name}: {(int)httpResponseMessage.StatusCode}");
                    }
                }
            }

            Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
        }
    }
}
