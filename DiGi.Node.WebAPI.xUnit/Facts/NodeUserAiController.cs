using DiGi.Node.Classes;
using DiGi.Node.Enums;
using Npgsql;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace DiGi.Node.WebAPI.xUnit
{
    public partial class Facts
    {
        // A token of the scope node.run that the validator accepts and the user directory lists.
        private static (string Token, Guid AccessTokenId) NodeRunTokenOf(NodeWebAPIHost nodeWebAPIHost, NodeUser nodeUser)
        {
            string token = nodeWebAPIHost.AccessTokenValidator.Issue(nodeUser.Email!, DiGi.WebAPI.Constants.AccessTokenScope.NodeRun);
            DiGi.WebAPI.Classes.AccessTokenIdentity accessTokenIdentity = nodeWebAPIHost.AccessTokenValidator.Identity(token);
            nodeWebAPIHost.UserDirectory.NodeAccessTokens.Add(new NodeAccessToken(accessTokenIdentity.Id, nodeUser.UserId, nodeUser.Email, accessTokenIdentity.Name, accessTokenIdentity.Scope, DateTimeOffset.UtcNow));

            return (token, accessTokenIdentity.Id);
        }

        private static async Task<string> ErrorCodeAsync(HttpResponseMessage httpResponseMessage, HttpStatusCode httpStatusCode)
        {
            return (await ReadAsync<NodeErrorResult>(httpResponseMessage, httpStatusCode)).Code!;
        }

        /// <summary>
        /// Proves the request of a token (19 §5): 202 with a job that waits, the answer closed to the token and to the Assistant, open to the user's session, and a token's cancel under "Ask" answered 403 <c>AskUser</c> with one event.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserAi_TokenAsks_UserAnswers()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string session = SessionOf(nodeWebAPIHost, nodeUser);
            (string token, _) = NodeRunTokenOf(nodeWebAPIHost, nodeUser);
            (Guid nodeId, _) = await PairClaimableMachineAsync(nodeWebAPIHost, nodeUser);
            Guid packageId = await InsertUserRoutePackageAsync(npgsqlConnection, "AiFact", "1.0.0", null, null, null, null);

            using HttpResponseMessage httpResponseMessage_Token = await PostJobAsync(nodeWebAPIHost, token, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            NodeJob nodeJob = await ReadAsync<NodeJob>(httpResponseMessage_Token, HttpStatusCode.Accepted);
            Assert.Equal((NodeJobStatus.AwaitingApproval, NodeJobCreator.AccessToken), (nodeJob.Status, nodeJob.CreatedBy));

            using HttpResponseMessage httpResponseMessage_Poll = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, $"node/user/jobs/{nodeJob.Id}", token);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Poll.StatusCode);

            string route = $"node/user/jobs/{nodeJob.Id}/approve";
            using HttpResponseMessage httpResponseMessage_ByToken = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, token);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_ByToken.StatusCode);

            using HttpResponseMessage httpResponseMessage_ByAssistant = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, session, null, DiGi.Node.Constants.HeaderName.SubjectAssistant);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotForModels, await ErrorCodeAsync(httpResponseMessage_ByAssistant, HttpStatusCode.Forbidden));

            using HttpResponseMessage httpResponseMessage_ByRobot = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, session, null, "Robot");
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_ByRobot.StatusCode);

            using HttpResponseMessage httpResponseMessage_Approve = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, route, session);
            Assert.Equal(NodeJobStatus.Queued, (await ReadAsync<NodeJob>(httpResponseMessage_Approve)).Status);

            // Its own job the token may cancel; one the user started it may not, and the user is told once.
            using HttpResponseMessage httpResponseMessage_CancelOwn = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{nodeJob.Id}/cancel", token);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_CancelOwn.StatusCode);

            using HttpResponseMessage httpResponseMessage_User = await PostJobAsync(nodeWebAPIHost, session, packageId, NodeJobTarget.Node, nodeId, "{}", Guid.NewGuid());
            NodeJob nodeJob_User = await ReadAsync<NodeJob>(httpResponseMessage_User);
            for (int i = 0; i < 2; i++)
            {
                using HttpResponseMessage httpResponseMessage_Cancel = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, $"node/user/jobs/{nodeJob_User.Id}/cancel", token);
                Assert.Equal(DiGi.Node.Constants.NodeErrorCode.AskUser, await ErrorCodeAsync(httpResponseMessage_Cancel, HttpStatusCode.Forbidden));
            }

            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.CancelRequested} AND job_id = '{nodeJob_User.Id}'"));
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT status FROM node.job WHERE id = '{nodeJob_User.Id}'"));
        }

        /// <summary>
        /// Proves <c>node/user/ai</c> (19 §6): closed to tokens and models; loosening needs a fresh session and tightening does not; what cannot be allowed is refused with 400; while paused a token neither runs nor reads and the user still does.
        /// <para>Skips without the test database of D12 (<c>Node_WebAPI_PostgreSQL_Test.conf</c> in <c>DiGi.Test/user files</c>).</para>
        /// </summary>
        [MediumSkippableFact]
        public async Task NodeUserAiController_PermissionsAndPause()
        {
            await using NodeWebAPIHost nodeWebAPIHost = await NodeWebAPIHost.CreateAsync();
            Skip.IfNot(nodeWebAPIHost.HasDatabase, "Node_WebAPI_PostgreSQL_Test.conf is needed in DiGi.Test/user files.");

            await using NpgsqlConnection npgsqlConnection = await OpenNodeWebAPIDatabaseAsync();

            NodeUser nodeUser = nodeWebAPIHost.UserDirectory.CreateUser();
            string session = SessionOf(nodeWebAPIHost, nodeUser);
            string session_Stale = TokenString(nodeWebAPIHost.SecurityKeyManager, nodeUser.Email, null)!;
            (string token, Guid accessTokenId) = NodeRunTokenOf(nodeWebAPIHost, nodeUser);

            using HttpResponseMessage httpResponseMessage_Get = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/ai/permissions", session);
            NodeAiPermissionsResult nodeAiPermissionsResult = await ReadAsync<NodeAiPermissionsResult>(httpResponseMessage_Get);
            Assert.False(nodeAiPermissionsResult.Paused);
            Assert.Equal([NodePermissionSubject.Assistant, NodePermissionSubject.AccessToken], nodeAiPermissionsResult.Subjects!.Select(x => x.Subject));
            Assert.All(nodeAiPermissionsResult.Subjects!, x => Assert.Equal(NodePermissionMode.AskMe, x.Settings!.Mode));

            using HttpResponseMessage httpResponseMessage_ByAssistant = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/ai/permissions", session, null, DiGi.Node.Constants.HeaderName.SubjectAssistant);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.NotForModels, await ErrorCodeAsync(httpResponseMessage_ByAssistant, HttpStatusCode.Forbidden));

            using HttpResponseMessage httpResponseMessage_ByToken = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/ai/permissions", token);
            Assert.Equal(HttpStatusCode.Unauthorized, httpResponseMessage_ByToken.StatusCode);

            async Task<HttpResponseMessage> SetAsync(string bearer, NodePermissionSettings nodePermissionSettings, Guid id)
            {
                return await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/ai/permissions", bearer, new NodeAiPermissionRequest(NodePermissionSubject.AccessToken, id, nodePermissionSettings, false));
            }

            NodePermissionSettings automatic = new(NodePermissionMode.AutomaticOwnMachines, null, null, null);
            using HttpResponseMessage httpResponseMessage_Stale = await SetAsync(session_Stale, automatic, accessTokenId);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.SessionNotFresh, await ErrorCodeAsync(httpResponseMessage_Stale, HttpStatusCode.Forbidden));

            using HttpResponseMessage httpResponseMessage_Fresh = await SetAsync(session, automatic, accessTokenId);
            Assert.Equal(NodePermissionMode.AutomaticOwnMachines, (await ReadAsync<NodeAiPermissionsResult>(httpResponseMessage_Fresh)).Subjects![1].Settings!.Mode);

            using HttpResponseMessage httpResponseMessage_Tighten = await SetAsync(session_Stale, new NodePermissionSettings(NodePermissionMode.ReadOnly, null, null, null), accessTokenId);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Tighten.StatusCode);

            using HttpResponseMessage httpResponseMessage_Shared = await SetAsync(session, new NodePermissionSettings(NodePermissionMode.Custom, [new NodePermissionChoice(NodePermissionAction.ChangeSharedData, NodePermission.Allow)], null, null), accessTokenId);
            Assert.Equal(HttpStatusCode.BadRequest, httpResponseMessage_Shared.StatusCode);

            using HttpResponseMessage httpResponseMessage_Unknown = await SetAsync(session, automatic, Guid.NewGuid());
            Assert.Equal(HttpStatusCode.NotFound, httpResponseMessage_Unknown.StatusCode);
            Assert.Equal("1", await ScalarAsync(npgsqlConnection, $"SELECT count(*) FROM node.event WHERE type = {(int)NodeEventType.PermissionsLoosened} AND recipient_user_id = {nodeUser.UserId}"));

            using HttpResponseMessage httpResponseMessage_Pause = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/ai/pause", session_Stale, new NodeAiPauseRequest(true, false));
            Assert.True((await ReadAsync<NodeAiPermissionsResult>(httpResponseMessage_Pause)).Paused);

            using HttpResponseMessage httpResponseMessage_Read_Token = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/jobs", token);
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.AiPaused, await ErrorCodeAsync(httpResponseMessage_Read_Token, HttpStatusCode.Forbidden));

            using HttpResponseMessage httpResponseMessage_Read_User = await SendUserAsync(nodeWebAPIHost, HttpMethod.Get, "node/user/jobs", session);
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage_Read_User.StatusCode);

            using HttpResponseMessage httpResponseMessage_Resume = await SendUserAsync(nodeWebAPIHost, HttpMethod.Post, "node/user/ai/pause", session_Stale, new NodeAiPauseRequest(false, false));
            Assert.Equal(DiGi.Node.Constants.NodeErrorCode.SessionNotFresh, await ErrorCodeAsync(httpResponseMessage_Resume, HttpStatusCode.Forbidden));
        }
    }
}
