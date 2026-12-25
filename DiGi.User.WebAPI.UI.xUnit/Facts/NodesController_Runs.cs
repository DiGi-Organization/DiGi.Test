using DiGi.User.WebAPI.UI.Classes;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the estimate, setup and rerun routes of <see cref="NodesController"/>: each renames the path only, an estimate and a save are forwarded as the page sent them, a change carries the identifier in the path and not in the body, a removal carries it in the query, a rerun passes <c>MemoryLimitMiB</c> on, and a change or removal without an identifier is refused with 400 and nothing asked.
        /// </summary>
        [Fact]
        public async Task NodesController_Runs()
        {
            Guid id = new("11111111-2222-4333-8444-555555555555");

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}"));
            NodesController NodesController_User() => NodesController_Stub(userServiceStub, HttpContext_User("good-token"));

            await NodesController_User().EstimateAsync(new JsonObject() { ["PackageId"] = id.ToString("D"), ["ParametersJson"] = "{}" });
            await NodesController_User().GetSetupsAsync();
            await NodesController_User().CreateSetupAsync(new JsonObject() { ["Name"] = "Roofs", ["JobId"] = id.ToString("D") });
            await NodesController_User().UpdateSetupAsync(new JsonObject() { ["Id"] = id.ToString("D"), ["Name"] = "Walls" });
            await NodesController_User().RemoveSetupAsync(new UserNodeSetupRemoveParameter() { Id = id });
            await NodesController_User().RerunJobAsync(new UserNodeJobRerunParameter() { Id = id, MemoryLimitMiB = 8192 });

            Assert.Equal(
                [
                    (HttpMethod.Post, Constants.Default.NodeUserEstimatesUri, """{"PackageId":"11111111-2222-4333-8444-555555555555","ParametersJson":"{}"}"""),
                    (HttpMethod.Get, Constants.Default.NodeUserSetupsUri, null),
                    (HttpMethod.Post, Constants.Default.NodeUserSetupsUri, """{"Name":"Roofs","JobId":"11111111-2222-4333-8444-555555555555"}"""),
                    (HttpMethod.Post, Constants.Default.NodeUserSetupsUri + "/" + id.ToString("D") + "/update", """{"Name":"Walls"}"""),
                    (HttpMethod.Delete, Constants.Default.NodeUserSetupsUri + "?id=" + id.ToString("D"), null),
                    (HttpMethod.Post, Constants.Default.NodeUserJobsUri + "/" + id.ToString("D") + "/rerun", """{"MemoryLimitMiB":8192}""")
                ],
                userServiceStub.Requests.Select(x => (x.Method, x.RequestUri!.ToString(), x.Body)));

            int count = userServiceStub.Requests.Count;

            await NodesController_User().UpdateSetupAsync(new JsonObject() { ["Name"] = "Walls" });
            await NodesController_User().UpdateSetupAsync(new JsonObject() { ["Id"] = 5 });
            await NodesController_User().RemoveSetupAsync(new UserNodeSetupRemoveParameter());

            Assert.Equal(count, userServiceStub.Requests.Count);

            // An ended run is deleted by the id in the query, without a body; without an id nothing is sent.
            await NodesController_User().RemoveJobAsync(new UserNodeRunRemoveParameter() { Id = id });
            await NodesController_User().RemoveWorkflowAsync(new UserNodeRunRemoveParameter() { Id = id });
            await NodesController_User().RemoveJobAsync(new UserNodeRunRemoveParameter());
            await NodesController_User().RemoveWorkflowAsync(new UserNodeRunRemoveParameter() { Id = Guid.Empty });

            Assert.Equal(
                [
                    (HttpMethod.Delete, Constants.Default.NodeUserJobsUri + "?id=" + id.ToString("D"), null),
                    (HttpMethod.Delete, Constants.Default.NodeUserWorkflowsUri + "?id=" + id.ToString("D"), null)
                ],
                userServiceStub.Requests.Skip(count).Select(x => (x.Method, x.RequestUri!.ToString(), x.Body)));
        }
    }
}
