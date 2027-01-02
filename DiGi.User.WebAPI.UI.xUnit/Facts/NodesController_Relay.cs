using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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
        /// Tests <see cref="Convert.ToActionResult(Classes.UserServiceResponse?, bool)"/> - the one place the relay's answer mapping lives: a 200 body is passed through as JSON, every other status is mirrored without a body (an upstream failure body carries the service's own diagnostics), and an upstream that answered nothing at all is 503. A 401 is mirrored with nothing cleared, so the page can still refresh the session.
        /// </summary>
        [Fact]
        public void Convert_ToActionResult()
        {
            ContentResult contentResult = Assert.IsType<ContentResult>(new UserServiceResponse(StatusCodes.Status200OK, """{"NodeOverviews":[]}""", null).ToActionResult());
            Assert.Equal("""{"NodeOverviews":[]}""", contentResult.Content);
            Assert.Equal("application/json", contentResult.ContentType);

            foreach (int statusCode in new int[] { 400, 401, 403, 404, 409, 413, 415, 429, 500, 503 })
            {
                IActionResult actionResult = new UserServiceResponse(statusCode, """{"error":"diagnostics"}""", null).ToActionResult();
                StatusCodeResult statusCodeResult = Assert.IsType<StatusCodeResult>(actionResult);
                Assert.Equal(statusCode, statusCodeResult.StatusCode);
            }

            // A 200 without a usable body has nothing to pass through and is mirrored as it stands.
            // The one failure whose body is passed on: a plan refusal, with its code and sentence only.
            ContentResult contentResult_Plan = Assert.IsType<ContentResult>(new UserServiceResponse(StatusCodes.Status403Forbidden, """{"_type":"x","Code":"PackageNotInPlan","Message":"Ask the operator.","TraceId":"diagnostics"}""", null).ToActionResult());
            Assert.Equal((StatusCodes.Status403Forbidden, """{"Code":"PackageNotInPlan","Message":"Ask the operator."}"""), (contentResult_Plan.StatusCode, contentResult_Plan.Content));

            foreach (string json in new string[] { """{"Code":"NotForModels","Message":"diagnostics"}""", """{"Code":"PackageNotInPlan"}""", """[{"Code":"PackageNotInPlan","Message":"x"}]""" })
            {
                Assert.IsType<StatusCodeResult>(new UserServiceResponse(StatusCodes.Status403Forbidden, json, null).ToActionResult());
            }

            Assert.IsType<StatusCodeResult>(new UserServiceResponse(StatusCodes.Status500InternalServerError, """{"Code":"PackageNotInPlan","Message":"x"}""", null).ToActionResult());

            Assert.Equal(StatusCodes.Status200OK, Assert.IsType<StatusCodeResult>(new UserServiceResponse(StatusCodes.Status200OK, null, null).ToActionResult()).StatusCode);

            Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsType<StatusCodeResult>(((UserServiceResponse?)null).ToActionResult()).StatusCode);
        }

        /// <summary>
        /// Tests <see cref="NodesController.GetAsync(System.Threading.CancellationToken)"/>: 401 without a cookie and nothing asked; the machine list read from <see cref="Constants.Default.NodeUserNodesUri"/> with the cookie token as <c>Bearer</c>; a 200 body passed through; a refusal (404) and a service fault (500) mirrored without their bodies; an unreachable service 503.
        /// </summary>
        [Fact]
        public async Task NodesController_GetAsync()
        {
            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User(null)).GetAsync()));
            Assert.Empty(userServiceStub_Unused.Requests);

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"NodeOverviews":[]}"""));
            ContentResult contentResult = Assert.IsType<ContentResult>(await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetAsync());
            Assert.Equal("""{"NodeOverviews":[]}""", contentResult.Content);
            Assert.Equal(Constants.Default.NodeUserNodesUri, userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Equal("Bearer good-token", userServiceStub.Requests[0].Authorization);

            foreach (HttpStatusCode httpStatusCode in new HttpStatusCode[] { HttpStatusCode.NotFound, HttpStatusCode.InternalServerError })
            {
                UserServiceStub userServiceStub_Refused = new((httpRequestMessage, body) => UserServiceJson(httpStatusCode, """{"error":"diagnostics"}"""));
                IActionResult actionResult = await NodesController_Stub(userServiceStub_Refused, HttpContext_User("good-token")).GetAsync();
                Assert.Equal((int)httpStatusCode, StatusCode(actionResult));
                Assert.IsType<StatusCodeResult>(actionResult);
            }

            UserServiceStub userServiceStub_Down = new((httpRequestMessage, body) => throw new HttpRequestException("No connection could be made"));
            Assert.Equal(StatusCodes.Status503ServiceUnavailable, StatusCode(await NodesController_Stub(userServiceStub_Down, HttpContext_User("good-token")).GetAsync()));
        }

        /// <summary>
        /// Tests <see cref="NodesController.RemoveAsync(UserNodeRemoveParameter?, System.Threading.CancellationToken)"/> and <see cref="NodesController.SetDefaultAsync(UserNodeDefaultParameter?, System.Threading.CancellationToken)"/>: the removal travels as a DELETE with <c>id</c> in the query, the default as a POST to <c>{id}/default</c> with the body <c>{"IsDefault":...}</c> - the upstream's wire name, no identifier in the body - and a body without an identifier or without an answer is refused here with 400 and nothing asked.
        /// </summary>
        [Fact]
        public async Task NodesController_RemoveAsync_SetDefaultAsync()
        {
            Guid id = new("8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"Id":"8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d"}"""));

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).RemoveAsync(new UserNodeRemoveParameter() { Id = id });
            Assert.Equal(HttpMethod.Delete, userServiceStub.Requests[0].Method);
            Assert.Equal(Constants.Default.NodeUserNodesUri + "?id=" + id.ToString("D"), userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Null(userServiceStub.Requests[0].Body);

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).SetDefaultAsync(new UserNodeDefaultParameter() { Id = id, IsDefault = true });
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[1].Method);
            Assert.Equal(Constants.Default.NodeUserNodesUri + "/" + id.ToString("D") + "/default", userServiceStub.Requests[1].RequestUri?.ToString());
            Assert.Equal("""{"IsDefault":true}""", userServiceStub.Requests[1].Body);

            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).RemoveAsync(new UserNodeRemoveParameter())));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).RemoveAsync(new UserNodeRemoveParameter() { Id = Guid.Empty })));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).SetDefaultAsync(new UserNodeDefaultParameter() { Id = id })));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).SetDefaultAsync(new UserNodeDefaultParameter() { IsDefault = true })));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User(null)).SetDefaultAsync(new UserNodeDefaultParameter() { Id = id, IsDefault = true })));
            Assert.Empty(userServiceStub_Unused.Requests);
        }

        /// <summary>
        /// Tests <see cref="NodesController.SetMachineSettingsAsync(UserNodeMachineSettingsParameter?, System.Threading.CancellationToken)"/> (DiGi.Node D179): a POST to <c>{id}/settings</c> from <c>user/nodes/machine/settings</c> with only the members to change, under the upstream's wire names; a body without an identifier or without a value is refused here with 400 and nothing asked.
        /// </summary>
        [Fact]
        public async Task NodesController_SetMachineSettingsAsync()
        {
            Guid id = new("8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"Id":"8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d"}"""));
            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).SetMachineSettingsAsync(new UserNodeMachineSettingsParameter() { Id = id, DisplayName = string.Empty, MaxCpuPercent = 50 });
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[0].Method);
            Assert.Equal(Constants.Default.NodeUserNodesUri + "/" + id.ToString("D") + "/settings", userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Equal("""{"DisplayName":"","MaxCpuPercent":50}""", userServiceStub.Requests[0].Body);

            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).SetMachineSettingsAsync(new UserNodeMachineSettingsParameter() { Id = id })));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).SetMachineSettingsAsync(new UserNodeMachineSettingsParameter() { MaxCpuPercent = 50 })));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User(null)).SetMachineSettingsAsync(new UserNodeMachineSettingsParameter() { Id = id, MaxCpuPercent = 50 })));
            Assert.Empty(userServiceStub_Unused.Requests);
        }

        /// <summary>
        /// Tests <see cref="NodesController.ClearDisputeAsync(UserNodeDisputeClearParameter?, System.Threading.CancellationToken)"/>: a POST to <c>{id}/dispute/clear</c> with the empty JSON object and the cookie token as <c>Bearer</c>; a body without an identifier is refused here with 400 and no cookie with 401, nothing asked; the refusals the page explains (403, 404, 409) are passed on without their bodies.
        /// </summary>
        [Fact]
        public async Task NodesController_ClearDisputeAsync()
        {
            Guid id = new("8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"Id":"8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d"}"""));
            Assert.IsType<ContentResult>(await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).ClearDisputeAsync(new UserNodeDisputeClearParameter() { Id = id }));
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[0].Method);
            Assert.Equal(Constants.Default.NodeUserNodesUri + "/" + id.ToString("D") + "/dispute/clear", userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Equal("{}", userServiceStub.Requests[0].Body);
            Assert.Equal("Bearer good-token", userServiceStub.Requests[0].Authorization);

            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).ClearDisputeAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).ClearDisputeAsync(new UserNodeDisputeClearParameter())));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).ClearDisputeAsync(new UserNodeDisputeClearParameter() { Id = Guid.Empty })));
            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User(null)).ClearDisputeAsync(new UserNodeDisputeClearParameter() { Id = id })));
            Assert.Empty(userServiceStub_Unused.Requests);

            foreach (HttpStatusCode httpStatusCode in new HttpStatusCode[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.Conflict })
            {
                UserServiceStub userServiceStub_Refused = new((httpRequestMessage, body) => UserServiceJson(httpStatusCode, """{"error":"diagnostics"}"""));
                IActionResult actionResult = await NodesController_Stub(userServiceStub_Refused, HttpContext_User("good-token")).ClearDisputeAsync(new UserNodeDisputeClearParameter() { Id = id });
                Assert.Equal((int)httpStatusCode, Assert.IsType<StatusCodeResult>(actionResult).StatusCode);
            }
        }

        /// <summary>
        /// Tests <see cref="NodesController.GetPairingAsync(string?, System.Threading.CancellationToken)"/> and <see cref="NodesController.ApprovePairingAsync(JsonObject?, System.Threading.CancellationToken)"/>: the page's <c>code</c> reaches the upstream as <c>userCode</c>, escaped as a query value, and the approval body is forwarded as the page sent it - the upstream's own wire names.
        /// </summary>
        [Fact]
        public async Task NodesController_GetPairingAsync_ApprovePairingAsync()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}"));

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetPairingAsync("AB CD");
            Assert.Equal(Constants.Default.NodeUserPairingsUri + "?userCode=AB%20CD", userServiceStub.Requests[0].RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer good-token", userServiceStub.Requests[0].Authorization);

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetPairingAsync(null);
            Assert.Equal(Constants.Default.NodeUserPairingsUri, userServiceStub.Requests[1].RequestUri?.ToString());

            JsonObject jsonObject = [];
            jsonObject["UserCode"] = "ABCD1234";
            jsonObject["Name"] = "Laptop";

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).ApprovePairingAsync(jsonObject);
            Assert.Equal(Constants.Default.NodeUserPairingsUri + "/approve", userServiceStub.Requests[2].RequestUri?.ToString());
            Assert.Equal("""{"UserCode":"ABCD1234","Name":"Laptop"}""", userServiceStub.Requests[2].Body);
        }

        /// <summary>
        /// Tests the job routes of <see cref="NodesController"/>: a run is forwarded as the page sent it, the list keeps the upstream's <c>state</c> and <c>take</c> names, one job is read by identifier in the path, a cancel carries the empty JSON object the upstream checks the content type of, and a rerun relays <c>PackageId</c> and <c>RequestId</c> only when they were sent - the identifier itself travelling in the path.
        /// </summary>
        [Fact]
        public async Task NodesController_Jobs()
        {
            Guid id = new("11111111-2222-4333-8444-555555555555");
            Guid packageId = new("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
            Guid requestId = new("99999999-8888-4777-8666-555555555555");

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}"));

            JsonObject jsonObject_Create = [];
            jsonObject_Create["PackageId"] = packageId;
            jsonObject_Create["Target"] = 2;
            jsonObject_Create["InputJson"] = "{}";
            jsonObject_Create["RequestId"] = requestId;

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).CreateJobAsync(jsonObject_Create);
            Assert.Equal(HttpMethod.Post, userServiceStub.Requests[0].Method);
            Assert.Equal(Constants.Default.NodeUserJobsUri, userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Equal($$"""{"PackageId":"{{packageId}}","Target":2,"InputJson":"{}","RequestId":"{{requestId}}"}""", userServiceStub.Requests[0].Body);

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetJobsAsync(3, 10, null);
            Assert.Equal(Constants.Default.NodeUserJobsUri + "?state=3&take=10", userServiceStub.Requests[1].RequestUri?.ToString());

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetJobsAsync(null, null, null);
            Assert.Equal(Constants.Default.NodeUserJobsUri, userServiceStub.Requests[2].RequestUri?.ToString());

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetJobAsync(id);
            Assert.Equal(Constants.Default.NodeUserJobsUri + "/" + id.ToString("D"), userServiceStub.Requests[3].RequestUri?.ToString());

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).CancelJobAsync(new UserNodeJobCancelParameter() { Id = id });
            Assert.Equal(Constants.Default.NodeUserJobsUri + "/" + id.ToString("D") + "/cancel", userServiceStub.Requests[4].RequestUri?.ToString());
            Assert.Equal("{}", userServiceStub.Requests[4].Body);

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).RerunJobAsync(new UserNodeJobRerunParameter() { Id = id, PackageId = packageId, RequestId = requestId });
            Assert.Equal(Constants.Default.NodeUserJobsUri + "/" + id.ToString("D") + "/rerun", userServiceStub.Requests[5].RequestUri?.ToString());
            Assert.Equal($$"""{"PackageId":"{{packageId}}","RequestId":"{{requestId}}"}""", userServiceStub.Requests[5].Body);

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).RerunJobAsync(new UserNodeJobRerunParameter() { Id = id });
            Assert.Equal("{}", userServiceStub.Requests[6].Body);

            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).GetJobAsync(null)));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).CancelJobAsync(new UserNodeJobCancelParameter())));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).RerunJobAsync(new UserNodeJobRerunParameter() { Id = Guid.Empty })));
            Assert.Empty(userServiceStub_Unused.Requests);
        }

        /// <summary>
        /// Tests <see cref="NodesController.GetFitAsync(System.Guid?, System.Threading.CancellationToken)"/>, the event routes and their read: the fit travels as the identifier in the path, the event list keeps the upstream's filter names, and the read body is forwarded as the page sent it.
        /// </summary>
        [Fact]
        public async Task NodesController_Fit_Events()
        {
            Guid id = new("11111111-2222-4333-8444-555555555555");
            Guid id_Job = new("22222222-3333-4444-8555-666666666666");

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}"));

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetFitAsync(id);
            Assert.Equal(Constants.Default.NodeUserNodesUri + "/" + id.ToString("D") + "/fit", userServiceStub.Requests[0].RequestUri?.ToString());

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetEventsSummaryAsync();
            Assert.Equal(Constants.Default.NodeUserEventsUri + "/summary", userServiceStub.Requests[1].RequestUri?.ToString());

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetEventsAsync(5, 10, id, id_Job, "Jobs", "638_1&x", false);
            Assert.Equal(Constants.Default.NodeUserEventsUri + "?after=5&take=10&nodeId=" + id.ToString("D") + "&jobId=" + id_Job.ToString("D") + "&category=Jobs&before=638_1%26x&isRead=false", userServiceStub.Requests[2].RequestUri?.AbsoluteUri);

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetEventsAsync(null, null, null, null, null, null, null);
            Assert.Equal(Constants.Default.NodeUserEventsUri, userServiceStub.Requests[3].RequestUri?.ToString());

            JsonObject jsonObject = [];
            JsonArray jsonArray = [];
            jsonArray.Add(id);
            jsonObject["Ids"] = jsonArray;

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).ReadEventsAsync(jsonObject);
            Assert.Equal(Constants.Default.NodeUserEventsUri + "/read", userServiceStub.Requests[4].RequestUri?.ToString());
            Assert.Equal($$"""{"Ids":["{{id}}"]}""", userServiceStub.Requests[4].Body);

            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).GetFitAsync(null)));
            Assert.Empty(userServiceStub_Unused.Requests);
        }

        /// <summary>
        /// Tests the notification, settings and package routes of <see cref="NodesController"/>: each read reaches its upstream address, each write forwards the body as the page sent it (the upstream keeps only the members its contract declares), and the per-script fit travels as the identifier in the path.
        /// </summary>
        [Fact]
        public async Task NodesController_Notifications_Settings_Packages()
        {
            Guid packageId = new("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");

            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, "{}"));

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetNotificationsAsync();
            Assert.Equal(Constants.Default.NodeUserNotificationsUri, userServiceStub.Requests[0].RequestUri?.ToString());

            JsonObject jsonObject_Notifications = [];
            jsonObject_Notifications["NodeNotificationPreferences"] = new JsonArray();
            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).SetNotificationsAsync(jsonObject_Notifications);
            Assert.Equal(Constants.Default.NodeUserNotificationsUri, userServiceStub.Requests[1].RequestUri?.ToString());
            Assert.Equal("""{"NodeNotificationPreferences":[]}""", userServiceStub.Requests[1].Body);

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetSettingsAsync();
            Assert.Equal(Constants.Default.NodeUserSettingsUri, userServiceStub.Requests[2].RequestUri?.ToString());

            JsonObject jsonObject_Settings = [];
            jsonObject_Settings["Key"] = "nodes.maxPerAccount";
            jsonObject_Settings["Value"] = 5;
            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).SetSettingsAsync(jsonObject_Settings);
            Assert.Equal(Constants.Default.NodeUserSettingsUri, userServiceStub.Requests[3].RequestUri?.ToString());
            Assert.Equal("""{"Key":"nodes.maxPerAccount","Value":5}""", userServiceStub.Requests[3].Body);

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetPackagesAsync();
            Assert.Equal(Constants.Default.NodeUserPackagesUri, userServiceStub.Requests[4].RequestUri?.ToString());

            await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetPackageFitAsync(packageId);
            Assert.Equal(Constants.Default.NodeUserPackagesUri + "/" + packageId.ToString("D") + "/fit", userServiceStub.Requests[5].RequestUri?.ToString());
        }

        /// <summary>
        /// Tests <see cref="NodesController.GetCountiesAsync(string?, System.Threading.CancellationToken)"/>: 401 without a cookie and 400 without a text, nothing asked either time; the text escaped into <see cref="Constants.Default.AdministrativeAreal2DReferencesByNameUri"/> with no token presented, as the route is anonymous; a 200 body passed through and a failure mirrored without its body.
        /// </summary>
        [Fact]
        public async Task NodesController_GetCountiesAsync()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """[{"Id":1}]"""));

            Assert.Equal(StatusCodes.Status401Unauthorized, StatusCode(await NodesController_Stub(userServiceStub, HttpContext_User(null)).GetCountiesAsync("ryb")));

            foreach (string? text in new string?[] { null, string.Empty, "   " })
            {
                Assert.Equal(StatusCodes.Status400BadRequest, StatusCode(await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetCountiesAsync(text)));
            }

            Assert.Empty(userServiceStub.Requests);

            ContentResult contentResult = Assert.IsType<ContentResult>(await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetCountiesAsync("ryb&id=1 ł"));
            Assert.Equal("""[{"Id":1}]""", contentResult.Content);
            Assert.Equal(Constants.Default.AdministrativeAreal2DReferencesByNameUri + "?text=ryb%26id%3D1%20%C5%82", userServiceStub.Requests[0].RequestUri?.AbsoluteUri);
            Assert.Null(userServiceStub.Requests[0].Authorization);

            UserServiceStub userServiceStub_Failing = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.InternalServerError, "diagnostics"));
            Assert.Equal(StatusCodes.Status500InternalServerError, StatusCode(await NodesController_Stub(userServiceStub_Failing, HttpContext_User("good-token")).GetCountiesAsync("ryb")));
        }

        /// <summary>
        /// Tests <see cref="NodesController.GetReleaseAsync(System.Threading.CancellationToken)"/> and <see cref="NodesController.GetDownloadAsync(System.Threading.CancellationToken)"/>: the release description is read anonymously - the download page loads before anybody signs in, so no token is presented even with a session cookie - and the download is a 302 to the installer that asks nothing and changes nothing.
        /// </summary>
        [Fact]
        public async Task NodesController_ReleaseDownload()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.OK, """{"Version":"0.1.0"}"""));

            ContentResult contentResult = Assert.IsType<ContentResult>(await NodesController_Stub(userServiceStub, HttpContext_User("good-token")).GetReleaseAsync());
            Assert.Equal("""{"Version":"0.1.0"}""", contentResult.Content);
            Assert.Equal(Constants.Default.NodeReleasesUri + "/current", userServiceStub.Requests[0].RequestUri?.ToString());
            Assert.Null(userServiceStub.Requests[0].Authorization);

            Assert.Equal(StatusCodes.Status404NotFound, StatusCode(await NodesController_Stub(new((httpRequestMessage, body) => UserServiceJson(HttpStatusCode.NotFound, "")), HttpContext_User(null)).GetReleaseAsync()));

            UserServiceStub userServiceStub_Unused = new((httpRequestMessage, body) => throw new InvalidOperationException("The service must not be asked."));
            RedirectResult redirectResult = Assert.IsType<RedirectResult>(await NodesController_Stub(userServiceStub_Unused, HttpContext_User("good-token")).GetDownloadAsync());
            Assert.Equal(Constants.Default.NodeDownloadUri, redirectResult.Url);
            Assert.False(redirectResult.Permanent);
            Assert.Empty(userServiceStub_Unused.Requests);
        }
    }
}
