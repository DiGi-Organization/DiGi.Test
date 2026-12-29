using DiGi.Harness.Enums;
using DiGi.Harness.WebAPI.Classes;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DiGi.Harness.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests the chat widget's script against the harness it reads: the numbers it knows the error kinds by are those of <see cref="ErrorCategory"/>, each of them has a message of its own except the daily limit, whose words come from the server, and nothing in the script writes HTML, so a model's name can only ever be text.
        /// </summary>
        [Fact]
        public void HarnessChatScript()
        {
            // The test output is DiGi.Test/bin/<project>, three folders below the workspace.
            string path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DiGi.Harness.WebAPI", "DiGi.Harness.WebAPI", "wwwroot", "js", "harness-chat-core.js");
            string script = File.ReadAllText(path);

            string block = Regex.Match(script, @"const ERROR_CATEGORY = \{([^}]*)\}").Groups[1].Value;
            MatchCollection matches = Regex.Matches(block, @"(\w+): (\d+),");
            Assert.Equal(10, matches.Count);
            foreach (Match match in matches)
            {
                string name = match.Groups[1].Value;
                Assert.True(Enum.TryParse(name, out ErrorCategory errorCategory), name);
                Assert.Equal((int)errorCategory, int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
                Assert.Equal(errorCategory != ErrorCategory.DailyLimit, script.Contains($"case ERROR_CATEGORY.{name}:", StringComparison.Ordinal));
            }

            foreach (string text in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write" })
            {
                Assert.DoesNotContain(text, script, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Tests that a fault of this host during a turn arrives as <see cref="ErrorCategory.HostFault"/> in both closing events, so the client does not blame the model's service for it.
        /// </summary>
        [Fact]
        public async Task HarnessChatController_HostFault()
        {
            ChatSessionStore chatSessionStore = new(TimeSpan.FromHours(1), 5);
            using StubHttpClientFactory stubHttpClientFactory = new();
            StubHarnessHost stubHarnessHost = new(new HarnessUser("anna@example.test", "Anna", "token-anna"));
            string sessionId = JsonNode.Parse(Assert.IsType<ContentResult>(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubHarnessHost, stubHttpClientFactory).CreateSessionAsync(null)).Content!)!["Id"]!.GetValue<string>();

            HarnessChatController harnessChatController = new(HarnessConfiguration_Test(), chatSessionStore, stubHarnessHost, new FailingHttpClientFactory(), TimeProvider.System, new RequestLimitStore())
            {
                ControllerContext = Controller(HarnessConfiguration_Test(), chatSessionStore, stubHarnessHost, stubHttpClientFactory).ControllerContext,
            };
            await harnessChatController.MessageAsync(sessionId, new JsonObject { ["Text"] = "Hello" });

            List<JsonObject> events = Events(harnessChatController);
            Assert.Equal((int)ErrorCategory.HostFault, Assert.Single(events, x => TypeName(x) == "ErrorEvent")["ErrorCategory"]!.GetValue<int>());
            Assert.Equal((int)ErrorCategory.HostFault, Assert.Single(events, x => TypeName(x) == "TurnCompletedEvent")["TurnResult"]!["ErrorCategory"]!.GetValue<int>());
        }

        private sealed class FailingHttpClientFactory : IHttpClientFactory
        {
            public HttpClient CreateClient(string name)
            {
                throw new InvalidOperationException("No client.");
            }
        }
    }
}
