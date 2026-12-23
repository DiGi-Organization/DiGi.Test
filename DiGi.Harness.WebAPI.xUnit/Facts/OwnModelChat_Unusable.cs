using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace DiGi.Harness.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests a default model that cannot be used, once because its service is no longer offered and once because it is on a computer: the configuration lists it with the reason and keeps it as the default although DiGi's model is there, a session with it or with no model named is refused with 409 and the reason, and no model is called.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Unusable()
        {
            foreach ((string service, Guid? nodeId, string reason, string message) in new (string, Guid?, string, string)[]
            {
                ("gone", null, "ServiceRemoved", "This service is no longer offered."),
                ("service", Guid.NewGuid(), "NotCloud", "A model on a computer cannot be used here yet."),
            })
            {
                using OwnModelFixture ownModelFixture = new() { ModelService = service, ModelNodeId = nodeId, ModelIsDefault = true };
                string ownProviderName = "own:" + ownModelFixture.Id.ToString("D");

                JsonObject jsonObject = JsonNode.Parse(Assert.IsType<ContentResult>(await ownModelFixture.Controller("{}").ConfigurationAsync()).Content!)!.AsObject();
                Assert.Equal(ownProviderName, jsonObject["DefaultProviderName"]?.GetValue<string>());
                JsonArray jsonArray = jsonObject["Providers"]!.AsArray();
                Assert.Equal(2, jsonArray.Count);
                Assert.Null(jsonArray[0]!["Unusable"]);
                Assert.Equal(message, jsonArray[1]!["Unusable"]?.GetValue<string>());
                Assert.Equal(nodeId?.ToString("D"), jsonArray[1]!["NodeId"]?.GetValue<string>());

                foreach (string? providerName in new string?[] { ownProviderName, null })
                {
                    IActionResult actionResult = await ownModelFixture.Controller("{}").CreateSessionAsync(new JsonObject { ["Provider"] = providerName });
                    Assert.Equal(409, OwnModelChat_Status(actionResult));
                    string content = Assert.IsType<ContentResult>(actionResult).Content!;
                    Assert.Contains(reason, content);
                    Assert.Contains(message, content);
                }

                Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));
            }
        }

        /// <summary>
        /// Tests that an unusable model that is not the default is never called: with own models only there is no default, and a session with no model named is refused with 409 and that model's unusable message, never with 403 and "You have no model yet".
        /// </summary>
        [Fact]
        public async Task OwnModelChat_Unusable_NotChosen()
        {
            using OwnModelFixture ownModelFixture = new() { ModelService = "gone", AssistantAccess = 2 };

            JsonObject jsonObject = JsonNode.Parse(Assert.IsType<ContentResult>(await ownModelFixture.Controller("{}").ConfigurationAsync()).Content!)!.AsObject();
            Assert.Null(jsonObject["DefaultProviderName"]);
            Assert.Single(jsonObject["Providers"]!.AsArray());

            IActionResult actionResult = await ownModelFixture.Controller("{}").CreateSessionAsync(new JsonObject());
            Assert.Equal(409, OwnModelChat_Status(actionResult));
            string content = Assert.IsType<ContentResult>(actionResult).Content!;
            Assert.Contains("ServiceRemoved", content);
            Assert.Contains("This service is no longer offered.", content);
            Assert.DoesNotContain(ownModelFixture.Requests, x => x.Url.StartsWith("https://api.", StringComparison.Ordinal));
        }

        /// <summary>
        /// Tests that a list of connections that cannot be read is said with 503 and never answered as an empty one: neither the configuration nor a session with no model named falls back to DiGi's model.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_ModelsUnreadable()
        {
            using OwnModelFixture ownModelFixture = new() { ModelIsDefault = true, ModelsFail = true };

            IActionResult actionResult = await ownModelFixture.Controller("{}").ConfigurationAsync();
            Assert.Equal(503, OwnModelChat_Status(actionResult));
            Assert.Contains("could not be read", Assert.IsType<ContentResult>(actionResult).Content);

            Assert.Equal(503, OwnModelChat_Status(await ownModelFixture.Controller("{}").CreateSessionAsync(new JsonObject())));
        }

        /// <summary>
        /// Tests that a connection whose model name has a control character or more than 200 characters is not listed.
        /// </summary>
        [Fact]
        public async Task OwnModelChat_ModelName_NotOffered()
        {
            foreach ((string modelName, int count) in new (string, int)[] { ("bad\nname", 1), (new string('m', 201), 1), (new string('m', 200), 2) })
            {
                using OwnModelFixture ownModelFixture = new() { ModelName = modelName };
                JsonObject jsonObject = JsonNode.Parse(Assert.IsType<ContentResult>(await ownModelFixture.Controller("{}").ConfigurationAsync()).Content!)!.AsObject();
                Assert.Equal(count, jsonObject["Providers"]!.AsArray().Count);
            }
        }

        /// <summary>
        /// Tests <see cref="Query.ServiceName(IEnumerable{UserProvider}?, string?)"/>: the service with the same host is named whatever the path and casing, another host, no address and no list give null.
        /// </summary>
        [Fact]
        public void ServiceName()
        {
            UserProvider[] userProviders = [new("service", "Service", Protocol.OpenAI, "https://api.service.test/v1", null, 0, false), new("plain", null, Protocol.OpenAI, "https://plain.test/v1", null, 0, false)];

            Assert.Equal("Service", userProviders.ServiceName("https://API.service.test"));
            Assert.Equal("plain", userProviders.ServiceName("https://plain.test/other"));
            Assert.Null(userProviders.ServiceName("https://service.test/v1"));
            Assert.Null(userProviders.ServiceName(null));
            Assert.Null(((IEnumerable<UserProvider>?)null).ServiceName("https://api.service.test"));
        }
    }
}
