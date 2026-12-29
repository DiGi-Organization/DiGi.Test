using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using System;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the AI permission routes and the answers to the requests of AI models (10 §6, 19 §7): the permissions and the pause switch forward the page's body to <c>node/user/ai</c>; approve sends only <c>Always</c> and, when the user chose one, <c>NodeId</c>, and deny an empty object, each with the identifier in the upstream path; without an identifier 400 and without a session 401, and then nothing is asked of the service.
        /// </summary>
        [Fact]
        public async Task NodesController_Ai()
        {
            Guid id = new("11111111-2222-4333-8444-555555555555");
            Guid nodeId = new("22222222-3333-4444-8555-666666666666");

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}"));
            NodesController NodesController_User() => NodesController_Stub(userServiceStub, HttpContext_User("good-token"));

            await NodesController_User().GetAiPermissionsAsync();
            await NodesController_User().SetAiPermissionsAsync(new JsonObject() { ["Subject"] = 1, ["Settings"] = new JsonObject() { ["Mode"] = 1 } });
            await NodesController_User().PauseAiAsync(new JsonObject() { ["Paused"] = true, ["CancelJobs"] = false });
            await NodesController_User().ApproveJobAsync(new UserNodeApprovalParameter() { Id = id });
            await NodesController_User().ApproveJobAsync(new UserNodeApprovalParameter() { Id = id, NodeId = nodeId, Always = true });
            await NodesController_User().DenyJobAsync(new UserNodeDenialParameter() { Id = id });
            await NodesController_User().ApproveWorkflowAsync(new UserNodeApprovalParameter() { Id = id, Always = false });
            await NodesController_User().DenyWorkflowAsync(new UserNodeDenialParameter() { Id = id });

            string uri_Job = Constants.Default.NodeUserJobsUri + "/" + id.ToString("D");
            string uri_Workflow = Constants.Default.NodeUserWorkflowsUri + "/" + id.ToString("D");

            Assert.Equal(
                [
                    (HttpMethod.Get, Constants.Default.NodeUserAiUri + "/permissions", null),
                    (HttpMethod.Post, Constants.Default.NodeUserAiUri + "/permissions", """{"Subject":1,"Settings":{"Mode":1}}"""),
                    (HttpMethod.Post, Constants.Default.NodeUserAiUri + "/pause", """{"Paused":true,"CancelJobs":false}"""),
                    (HttpMethod.Post, uri_Job + "/approve", """{"Always":false}"""),
                    (HttpMethod.Post, uri_Job + "/approve", """{"Always":true,"NodeId":"22222222-3333-4444-8555-666666666666"}"""),
                    (HttpMethod.Post, uri_Job + "/deny", "{}"),
                    (HttpMethod.Post, uri_Workflow + "/approve", """{"Always":false}"""),
                    (HttpMethod.Post, uri_Workflow + "/deny", "{}")
                ],
                userServiceStub.Requests.ConvertAll(x => (x.Method, x.RequestUri!.ToString(), x.Body)));
            Assert.All(userServiceStub.Requests, x => Assert.Equal("Bearer good-token", x.Authorization));

            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            NodesController NodesController_Unused() => NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token"));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().ApproveJobAsync(new UserNodeApprovalParameter())));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Unused().DenyWorkflowAsync(new UserNodeDenialParameter() { Id = Guid.Empty })));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User(null)).GetAiPermissionsAsync()));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User(null)).ApproveWorkflowAsync(new UserNodeApprovalParameter() { Id = id })));
            Assert.Empty(userServiceStub_Unused.Requests);
        }
    }
}
