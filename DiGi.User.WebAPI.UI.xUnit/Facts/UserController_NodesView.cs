using DiGi.User.WebAPI.UI.Classes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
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
        /// Tests that the shipped Nodes and download views hold what <c>wwwroot/js/user.js</c> reads and calls: every <c>data-role</c> hook, one element around the run form and the job list (<c>setupNodeJobs</c> reads both), and the wiring calls. Every tab of the page links to a panel, and all panels but the first start hidden. The pairing block is rendered on both addresses, shown only by <c>/settings/nodes/pair</c>. The download page shows the warning before the button and types no version, checksum or number of days.
        /// </summary>
        [Fact]
        public async Task UserController_NodesView()
        {
            UserServiceStub userServiceStub = new((httpRequestMessage, body) => new HttpResponseMessage(HttpStatusCode.OK));

            WebApplicationBuilder webApplicationBuilder = WebApplication.CreateBuilder();
            webApplicationBuilder.WebHost.UseTestServer();
            await Modify.InitializeAsync(webApplicationBuilder.Services);
            webApplicationBuilder.Services.AddSingleton<IHttpClientFactory>(new UserServiceStubHttpClientFactory(userServiceStub));
            // The fixture layout of this assembly renders the Scripts section, as a host's layout does.
            webApplicationBuilder.Services.AddControllersWithViews()
                .AddApplicationPart(Assembly.GetExecutingAssembly())
                .AddApplicationPart(typeof(UserController).Assembly);

            await using WebApplication webApplication = webApplicationBuilder.Build();
            webApplication.MapControllers();
            await webApplication.StartAsync();

            using HttpClient httpClient = webApplication.GetTestClient();
            httpClient.DefaultRequestHeaders.Add("Cookie", $"{Constants.Default.UserTokenCookieName}=good-token");

            using HttpResponseMessage httpResponseMessage = await httpClient.GetAsync("settings/nodes");
            Assert.Equal(HttpStatusCode.OK, httpResponseMessage.StatusCode);
            string body = await httpResponseMessage.Content.ReadAsStringAsync();

            foreach (string role in new[]
            {
                "node-tabs", "jobs-tab-count",
                "banners", "list", "empty", "status",
                "pairing", "pairing-open", "pairing-code", "pairing-code-field", "pairing-machine", "pairing-error", "pairing-confirm", "pairing-name", "pairing-replace", "pairing-connect", "pairing-cancel",
                "run-script", "run-input", "run-machine", "run-submit", "run-form", "run-empty", "run-requirements", "run-parameters", "run-json", "run-fit", "run-reason", "run-message",
                "run-load", "run-save", "run-export", "run-import", "setups-panel", "setups", "setups-empty", "setups-message",
                "more", "job-missing",
                "filter-run-period", "filter-run-status", "more-note", "more-text", "filter-read", "filter-period", "filter-node", "filter-job", "filter-category", "older-note", "older-text", "read-all", "notifications",
                "older", "notifications-open", "notifications-dialog", "notifications-message", "notifications-save", "notifications-reset", "notifications-close"
            })
            {
                Assert.Contains($"data-role=\"{role}\"", body, StringComparison.Ordinal);
            }

            foreach (string id in new[] { "settings-nodes-machines", "settings-nodes-work", "activity", "limits" })
            {
                Assert.Contains($"id=\"{id}\"", body, StringComparison.Ordinal);
            }

            Assert.Matches(new Regex("id=\"settings-nodes-work\"[^>]*>\\s*<div id=\"run\"[^>]*>\\s*<section id=\"settings-nodes-run\"[\\s\\S]*?<section id=\"jobs\""), body);

            // Load stands where the run form's files are read, and Export follows Save; the saved setups are no card of their own.
            Assert.Matches(new Regex("data-role=\"run-load\"[\\s\\S]*?data-role=\"run-import\"[\\s\\S]*?data-role=\"run-save\"[\\s\\S]*?data-role=\"run-export\"[\\s\\S]*?data-role=\"run-submit\""), body);
            Assert.DoesNotContain("settings-nodes-setups", body, StringComparison.Ordinal);

            // Every tab links to a panel of the page - the hash is the tab's label in lower case - and only the first
            // panel is there before the script runs.
            string[] ids_Panel = [.. new Regex("role=\"tab\" href=\"#([^\"]+)\"").Matches(body).Select(match => match.Groups[1].Value)];
            Assert.Equal(["machines", "run", "jobs", "activity", "limits"], ids_Panel);
            Assert.Matches(new Regex("<div id=\"machines\">"), body);
            foreach (string id_Panel in ids_Panel.Skip(1))
            {
                Assert.Matches(new Regex($"id=\"{id_Panel}\"[^>]* hidden>"), body);
            }

            // The tabs are wired first: the other calls find their panels in place.
            Assert.InRange(body.IndexOf("digiUser.setupNodeTabs();", StringComparison.Ordinal), 0, body.IndexOf("digiUser.setupNodes(", StringComparison.Ordinal));

            foreach (string call in new[] { "setupNodes('settings-nodes-machines')", "setupNodePairing()", "setupNodeJobs('settings-nodes-work')", "setupNodeActivity('activity')", "setupNodeSettings('limits')" })
            {
                Assert.Contains($"digiUser.{call};", body, StringComparison.Ordinal);
            }

            // The download address is resolved, not left with its "~".
            Assert.Contains("href=\"/settings/nodes/download\"", body, StringComparison.Ordinal);
            Assert.Contains("href=\"/settings/nodes/download#collects\"", body, StringComparison.Ordinal);
            Assert.Matches(new Regex("<section id=\"settings-nodes-pairing\"[^>]* hidden=\"hidden\""), body);

            // The script imports the host's json-tree.js from the address the view gives it, "~" resolved.
            Assert.Contains("data-json-tree=\"/js/json-tree.js\"", body, StringComparison.Ordinal);

            using HttpResponseMessage httpResponseMessage_Pair = await httpClient.GetAsync("settings/nodes/pair?code=abc");
            string body_Pair = await httpResponseMessage_Pair.Content.ReadAsStringAsync();
            Assert.Matches(new Regex("<section id=\"settings-nodes-pairing\"(?![^>]* hidden=)[^>]*>"), body_Pair);

            using HttpResponseMessage httpResponseMessage_Download = await httpClient.GetAsync("settings/nodes/download");
            string body_Download = await httpResponseMessage_Download.Content.ReadAsStringAsync();

            foreach (string role in new[] { "release", "release-error", "button", "elsewhere", "checksum", "sha256", "copy", "copy-message" })
            {
                Assert.Contains($"data-role=\"{role}\"", body_Download, StringComparison.Ordinal);
            }

            Assert.Contains("digiUser.setupNodeDownload('settings-nodes-download');", body_Download, StringComparison.Ordinal);
            Assert.Contains("href=\"/user/nodes/download\"", body_Download, StringComparison.Ordinal);
            Assert.Contains("id=\"collects\"", body_Download, StringComparison.Ordinal);
            Assert.Contains("data-setting=\"retention.jobDays\"", body_Download, StringComparison.Ordinal);
            Assert.Contains("data-setting=\"retention.eventDays\"", body_Download, StringComparison.Ordinal);

            int index_Warning = body_Download.IndexOf("Windows protected your PC", StringComparison.Ordinal);
            Assert.InRange(index_Warning, 0, body_Download.IndexOf("data-role=\"button\"", StringComparison.Ordinal));

            Assert.All(userServiceStub.Requests, request => Assert.Equal(Constants.Default.UserSessionUri, request.RequestUri?.ToString()));

            await webApplication.StopAsync();
        }
    }
}
