using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the three routes that start a run - <see cref="NodesController.CreateJobAsync(JsonObject?, System.Threading.CancellationToken)"/>, <see cref="NodesController.RerunJobAsync(UserNodeJobRerunParameter?, System.Threading.CancellationToken)"/> and <see cref="NodesController.CreateWorkflowAsync(JsonObject?, System.Threading.CancellationToken)"/> - pass on why the service refused the values or the machines, with the code and the sentence only, and still pass on a plan refusal.
        /// <para>Every other failure stays without a body: another status, another code, a code at the wrong status, a body without a sentence, and a body that is not such an object. So does the same refusal on a route that starts nothing.</para>
        /// </summary>
        [Fact]
        public async Task NodesController_RunRefusal()
        {
            Guid id = new("8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

            Func<NodesController, Task<IActionResult>>[] runs =
            [
                x => x.CreateJobAsync([]),
                x => x.RerunJobAsync(new UserNodeJobRerunParameter() { Id = id }),
                x => x.CreateWorkflowAsync([])
            ];

            NodesController NodesController_Refused(int statusCode, string json)
            {
                return NodesController_Stub(new UserServiceStub((httpRequestMessage, body) => UserServiceJson((HttpStatusCode)statusCode, json)), HttpContext_User("good-token"));
            }

            foreach (Func<NodesController, Task<IActionResult>> run in runs)
            {
                foreach ((int statusCode, string code) in new (int, string)[] { (StatusCodes.Status400BadRequest, "InvalidRequest"), (StatusCodes.Status409Conflict, "FanOutLimitExceeded"), (StatusCodes.Status403Forbidden, "PackageNotInPlan") })
                {
                    IActionResult actionResult = await run(NodesController_Refused(statusCode, $$"""{"_type":"x","Code":"{{code}}","Message":"ASUS: too little memory.","TraceId":"diagnostics"}"""));
                    ContentResult contentResult = Assert.IsType<ContentResult>(actionResult);
                    Assert.Equal((statusCode, "application/json"), (contentResult.StatusCode, contentResult.ContentType));
                    Assert.Equal($$"""{"Code":"{{code}}","Message":"ASUS: too little memory."}""", contentResult.Content);
                }

                foreach ((int statusCode, string json) in new (int, string)[]
                {
                    (StatusCodes.Status400BadRequest, """{"Code":"Other","Message":"diagnostics"}"""),
                    (StatusCodes.Status400BadRequest, """{"Code":"FanOutLimitExceeded","Message":"diagnostics"}"""),
                    (StatusCodes.Status400BadRequest, """{"Code":"InvalidRequest"}"""),
                    (StatusCodes.Status400BadRequest, """{"title":"One or more validation errors occurred.","traceId":"diagnostics"}"""),
                    (StatusCodes.Status400BadRequest, """[{"Code":"InvalidRequest","Message":"x"}]"""),
                    (StatusCodes.Status400BadRequest, "not JSON"),
                    (StatusCodes.Status403Forbidden, """{"Code":"InvalidRequest","Message":"diagnostics"}"""),
                    (StatusCodes.Status409Conflict, """{"Code":"Conflict","Message":"diagnostics"}"""),
                    (StatusCodes.Status500InternalServerError, """{"Code":"InvalidRequest","Message":"diagnostics"}"""),
                    (StatusCodes.Status503ServiceUnavailable, """{"Code":"DatabaseUnavailable","Message":"diagnostics"}""")
                })
                {
                    Assert.Equal(statusCode, Assert.IsType<StatusCodeResult>(await run(NodesController_Refused(statusCode, json))).StatusCode);
                }
            }

            IActionResult actionResult_Cancel = await NodesController_Refused(StatusCodes.Status400BadRequest, """{"Code":"InvalidRequest","Message":"The job cannot be cancelled."}""").CancelJobAsync(new UserNodeJobCancelParameter() { Id = id });
            Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<StatusCodeResult>(actionResult_Cancel).StatusCode);
        }
    }
}
