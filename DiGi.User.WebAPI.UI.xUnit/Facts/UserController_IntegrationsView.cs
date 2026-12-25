using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DiGi.User.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the Integrations tab holds the card "AI models" above the access tokens: every <c>data-role</c> hook <c>wwwroot/js/user-models.js</c> reads, the text confirmed before the first key (D120) word for word, a key field that is never echoed, and the script loaded before it is wired.
        /// </summary>
        [Fact]
        public async Task UserController_IntegrationsView()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            webApplicationBuilder.Services.AddControllersWithViews()
                .AddApplicationPart(Assembly.GetExecutingAssembly())
                .AddApplicationPart(typeof(UserController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

            using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync("settings/integrations");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            string body = await httpResponseMessage.Content.ReadAsStringAsync();

            foreach (string role in new[]
            {
                "add", "add-reason", "status", "list", "empty",
                "limits-status", "limits", "own-usage", "limit-form", "limit-value", "limit-range", "limit-reset", "limit-off", "limit-message", "other-limits",
                "add-dialog", "add-form", "service", "key", "key-link", "fetch-models", "model", "name", "privacy", "service-name", "confirm", "add-message", "save", "cancel",
                "key-dialog", "key-form", "key-model", "new-key", "key-message", "key-cancel",
                "small-warning", "delete-dialog", "delete-text", "delete-rules", "delete-rules-too",
                "body", "pause", "pause-counts", "pause-cancel", "pause-message", "subjects", "hours", "hours-value", "hours-reset", "hours-message",
                "token-mode", "token-warning"
            })
            {
                Assert.Contains($"data-role=\"{role}\"", body, StringComparison.Ordinal);
            }

            string text = Regex.Replace(Regex.Replace(body, "<[^>]+>", string.Empty), "\\s+", " ");
            Assert.Contains("Your messages and everything the assistant looks up for you go to under your own contract: GIS data with addresses, your machines and jobs, and names of people who share machines with you. DiGi cannot call this data back.", text, StringComparison.Ordinal);
            Assert.Contains("You need an API key. A Claude or ChatGPT subscription does not work here.", text, StringComparison.Ordinal);
            Assert.Contains("set a monthly spending limit at the service", text, StringComparison.Ordinal);

            Assert.Equal(2, Regex.Count(body, "type=\"password\""));

            // The AI permissions card stands between the models and the tokens, and a node.run token is offered with its mode (19 §6).
            int index_Permissions = body.IndexOf("id=\"settings-ai-permissions\"", StringComparison.Ordinal);
            Assert.True(index_Permissions > body.IndexOf("id=\"settings-user-models\"", StringComparison.Ordinal) && index_Permissions < body.IndexOf("id=\"gis-access-tokens\"", StringComparison.Ordinal));
            Assert.Contains("digiUser.setupAiPermissions('settings-ai-permissions')", body, StringComparison.Ordinal);
            Assert.Contains("value=\"node.run\"", body, StringComparison.Ordinal);
            Assert.Contains("The model can start calculations on your machines without asking. Text it reads, for example a web page, could trick it into starting one. It cannot change shared data, run unsigned scripts or manage your machines.", text, StringComparison.Ordinal);

            int index_Models = body.IndexOf("id=\"settings-user-models\"", StringComparison.Ordinal);
            int index_Tokens = body.IndexOf("id=\"gis-access-tokens\"", StringComparison.Ordinal);
            Assert.True(index_Models >= 0 && index_Models < index_Tokens);

            int index_Script = body.IndexOf("/js/user-models.js", StringComparison.Ordinal);
            int index_Call = body.IndexOf("digiUser.setupUserModels('settings-user-models')", StringComparison.Ordinal);
            Assert.True(index_Script >= 0 && index_Script < index_Call);

            Assert.Empty(userServiceStub.Requests);

            await webApplication.StopAsync();
        }
    }
}
