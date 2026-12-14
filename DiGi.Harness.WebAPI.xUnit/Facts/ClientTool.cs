using DiGi.Harness.Classes;
using DiGi.Harness.WebAPI.Classes;
using DiGi.Harness.WebAPI.Enums;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace DiGi.Harness.WebAPI.xUnit
{
    public partial class Facts
    {
        private const string Stream_ClientToolUse = """
            event: message_start
            data: {"type":"message_start","message":{"usage":{"input_tokens":10,"output_tokens":1}}}

            event: content_block_start
            data: {"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"toolu_01","name":"get_selection","input":{}}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"{\"visibleOnly\":true}"}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":0}

            event: message_delta
            data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":20}}

            """;

        private static JsonArray ClientTools_Test()
        {
            return
            [
                new JsonObject
                {
                    ["name"] = "get_selection",
                    ["description"] = "Returns the selected objects of the 3D View.",
                    ["input_schema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["visibleOnly"] = new JsonObject { ["type"] = "boolean" } } },
                },
            ];
        }

        private static ChatSession ChatSession_Test(ChatSessionStore chatSessionStore, string ownerId = "anna@example.test")
        {
            ChatSession chatSession = new(Guid.NewGuid().ToString("N"), ownerId, new Conversation("anthropic", null), DateTimeOffset.UtcNow);
            Assert.True(chatSessionStore.Add(chatSession));
            return chatSession;
        }

        private static async Task WaitForClientToolCallAsync(ChatSession chatSession, string toolUseId)
        {
            for (int i = 0; i < 200 && !chatSession.ClientToolCalls.ContainsKey(toolUseId); i++)
            {
                await Task.Delay(10);
            }

            Assert.True(chatSession.ClientToolCalls.ContainsKey(toolUseId), $"The client tool call {toolUseId} was never registered.");
        }

        /// <summary>
        /// Tests the serialization of <see cref="ClientToolCallEvent"/>: a string round trip and a member-by-member copy.
        /// </summary>
        [Fact]
        public void ClientToolCallEvent_Serialization()
        {
            ClientToolCallEvent clientToolCallEvent = new("toolu_01", "get_selection", "{\"visibleOnly\":true}", 12.5);

            Core.xUnit.Query.SerializationCheck(clientToolCallEvent);

            ClientToolCallEvent clientToolCallEvent_Copy = new(clientToolCallEvent);
            Assert.Equal("toolu_01", clientToolCallEvent_Copy.ToolUseId);
            Assert.Equal("get_selection", clientToolCallEvent_Copy.ToolName);
            Assert.Equal("{\"visibleOnly\":true}", clientToolCallEvent_Copy.InputJson);
            Assert.Equal(12.5, clientToolCallEvent_Copy.ElapsedMilliseconds);
        }

        /// <summary>
        /// Tests a client tool through <see cref="HarnessChatController"/>: the declared tool is offered to the model, its call streams a <see cref="ClientToolCallEvent"/> between the started and completed events, the page's answer to <c>toolresults</c> reaches the model as the tool result with its content (JSON passed on as JSON text) and error flag, and the answer statuses: 404 for another user's session and for an unknown id, 204 for the answer, 409 for a second answer, 400 without an id, 401 signed out.
        /// </summary>
        [Fact]
        public async Task HarnessChatController_ClientTool()
        {
            ChatSessionStore chatSessionStore = new(TimeSpan.FromHours(1), 5);
            using StubHttpClientFactory stubHttpClientFactory = new();
            stubHttpClientFactory.Enqueue(Stream_ClientToolUse);
            stubHttpClientFactory.Enqueue(Stream_ThinkingAnswer);

            StubClientToolHost stubClientToolHost = new(new HarnessUser("anna@example.test", "Anna", "token-anna"));
            StubHarnessHost stubHarnessHost_Bob = new(new HarnessUser("bob@example.test", "Bob", "token-bob"));
            StubHarnessHost stubHarnessHost_None = new(null);

            string sessionId = JsonNode.Parse(Assert.IsType<ContentResult>(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubClientToolHost, stubHttpClientFactory).CreateSessionAsync(null)).Content!)!["Id"]!.GetValue<string>();
            ChatSession chatSession = chatSessionStore.ChatSessions[sessionId];

            HarnessChatController harnessChatController = Controller(HarnessConfiguration_Test(), chatSessionStore, stubClientToolHost, stubHttpClientFactory);

            Task<IActionResult> task_Message = harnessChatController.MessageAsync(sessionId, new JsonObject { ["Text"] = "What is selected?", ["ThinkingVisibility"] = "None", ["ClientTools"] = ClientTools_Test() });

            await WaitForClientToolCallAsync(chatSession, "toolu_01");

            JsonObject jsonObject_Answer = new() { ["ToolUseId"] = "toolu_01", ["Content"] = new JsonObject { ["count"] = 2, ["ids"] = new JsonArray("a", "b") }, ["IsError"] = true };

            Assert.Equal(401, StatusCode(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubHarnessHost_None, stubHttpClientFactory).ToolResultAsync(sessionId, jsonObject_Answer)));
            Assert.Equal(404, StatusCode(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubHarnessHost_Bob, stubHttpClientFactory).ToolResultAsync(sessionId, jsonObject_Answer)));
            Assert.Equal(404, StatusCode(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubClientToolHost, stubHttpClientFactory).ToolResultAsync(sessionId, new JsonObject { ["ToolUseId"] = "toolu_99", ["Content"] = "x" })));
            Assert.Equal(400, StatusCode(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubClientToolHost, stubHttpClientFactory).ToolResultAsync(sessionId, new JsonObject { ["Content"] = "x" })));
            Assert.Equal(400, StatusCode(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubClientToolHost, stubHttpClientFactory).ToolResultAsync(sessionId, new JsonObject { ["ToolUseId"] = "toolu_01", ["IsError"] = "yes" })));
            Assert.Equal(204, StatusCode(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubClientToolHost, stubHttpClientFactory).ToolResultAsync(sessionId, jsonObject_Answer)));
            Assert.Equal(409, StatusCode(await Controller(HarnessConfiguration_Test(), chatSessionStore, stubClientToolHost, stubHttpClientFactory).ToolResultAsync(sessionId, jsonObject_Answer)));

            Assert.IsType<EmptyResult>(await task_Message);

            Assert.Equal("get_selection", Assert.Single(stubClientToolHost.Declared).Name);
            Assert.Equal(2, stubHttpClientFactory.Count);
            Assert.Contains("\"get_selection\"", stubHttpClientFactory.Requests[0]);
            Assert.Contains("\"tool_use_id\":\"toolu_01\"", stubHttpClientFactory.Requests[1]);
            Assert.Contains("\"is_error\":true", stubHttpClientFactory.Requests[1]);

            ToolResultContent toolResultContent = Assert.IsType<ToolResultContent>(chatSession.Conversation.Messages[2].Contents![0]);
            Assert.Equal("toolu_01", toolResultContent.ToolUseId);
            Assert.Equal("{\"count\":2,\"ids\":[\"a\",\"b\"]}", toolResultContent.Text);
            Assert.True(toolResultContent.IsError);

            List<JsonObject> events = Events(harnessChatController);
            List<string> typeNames = events.ConvertAll(TypeName);
            int index_Started = typeNames.IndexOf("ToolCallStartedEvent");
            int index_Client = typeNames.IndexOf("ClientToolCallEvent");
            int index_Completed = typeNames.IndexOf("ToolCallCompletedEvent");
            Assert.True(index_Started >= 0 && index_Started < index_Client && index_Client < index_Completed, string.Join(", ", typeNames));

            JsonObject jsonObject_ClientToolCallEvent = events[index_Client];
            Assert.Equal("toolu_01", jsonObject_ClientToolCallEvent["ToolUseId"]!.GetValue<string>());
            Assert.Equal("get_selection", jsonObject_ClientToolCallEvent["ToolName"]!.GetValue<string>());
            Assert.True(JsonNode.Parse(jsonObject_ClientToolCallEvent["InputJson"]!.GetValue<string>())!["visibleOnly"]!.GetValue<bool>());
            Assert.True(events[index_Completed]["IsError"]!.GetValue<bool>());
            Assert.Equal("TurnCompletedEvent", typeNames[^1]);
        }

        /// <summary>
        /// Tests that declared client tools are ignored by a host without <see cref="Interfaces.IHarnessClientToolHost"/> and dropped when the host does not accept them, and that an invalid <c>ClientTools</c> declaration (not an array, a name with a space, duplicate names, a schema that is not an object schema) answers 400 before any model request.
        /// </summary>
        [Fact]
        public async Task HarnessChatController_ClientTools_Ignored()
        {
            HarnessUser harnessUser = new("anna@example.test", "Anna", "token-anna");

            foreach (Interfaces.IHarnessHost harnessHost in new Interfaces.IHarnessHost[] { new StubHarnessHost(harnessUser), new StubClientToolHost(harnessUser, ["other_tool"]) })
            {
                ChatSessionStore chatSessionStore = new(TimeSpan.FromHours(1), 5);
                using StubHttpClientFactory stubHttpClientFactory = new();
                stubHttpClientFactory.Enqueue(Stream_ThinkingAnswer);

                string sessionId = JsonNode.Parse(Assert.IsType<ContentResult>(await Controller(HarnessConfiguration_Test(), chatSessionStore, harnessHost, stubHttpClientFactory).CreateSessionAsync(null)).Content!)!["Id"]!.GetValue<string>();

                List<JsonNode> jsonNodes_Invalid =
                [
                    new JsonObject { ["name"] = "get_selection" },
                    new JsonArray(new JsonObject { ["name"] = "get selection", ["description"] = "x", ["input_schema"] = new JsonObject { ["type"] = "object" } }),
                    new JsonArray(ClientTools_Test()[0]!.DeepClone(), ClientTools_Test()[0]!.DeepClone()),
                    new JsonArray(new JsonObject { ["name"] = "get_selection", ["description"] = "x", ["input_schema"] = new JsonObject { ["type"] = "string" } }),
                ];

                foreach (JsonNode jsonNode_Invalid in jsonNodes_Invalid)
                {
                    Assert.Equal(400, StatusCode(await Controller(HarnessConfiguration_Test(), chatSessionStore, harnessHost, stubHttpClientFactory).MessageAsync(sessionId, new JsonObject { ["Text"] = "Hi", ["ClientTools"] = jsonNode_Invalid })));
                }

                Assert.Equal(0, stubHttpClientFactory.Count);

                Assert.IsType<EmptyResult>(await Controller(HarnessConfiguration_Test(), chatSessionStore, harnessHost, stubHttpClientFactory).MessageAsync(sessionId, new JsonObject { ["Text"] = "What is selected?", ["ClientTools"] = ClientTools_Test() }));

                Assert.Equal(1, stubHttpClientFactory.Count);
                Assert.DoesNotContain("get_selection", stubHttpClientFactory.Requests[0]);
                Assert.Empty(chatSessionStore.ChatSessions[sessionId].ClientToolCalls);
            }
        }

        /// <summary>
        /// Tests that a <see cref="ClientTool"/> call the page never answers returns an error result after the (shortened) timeout and is removed, so a late answer is unknown; and that a call waiting when its session is removed returns an error result at once.
        /// </summary>
        [Fact]
        public async Task ClientTool_Timeout()
        {
            ChatSessionStore chatSessionStore = new(TimeSpan.FromHours(1), 5);
            ChatSession chatSession = ChatSession_Test(chatSessionStore);
            ToolDefinition toolDefinition = new("get_selection", "Returns the selection.", "{\"type\":\"object\"}");

            List<HarnessEvent> harnessEvents = [];
            ClientTool clientTool = new(toolDefinition, chatSession, (harnessEvent, cancellationToken) =>
            {
                harnessEvents.Add(harnessEvent);
                return Task.CompletedTask;
            }, TimeSpan.FromMilliseconds(150));

            ToolResultContent toolResultContent = await clientTool.InvokeAsync(new ToolUseContent("toolu_01", "get_selection", "{}"));

            Assert.True(toolResultContent.IsError);
            Assert.Equal("toolu_01", toolResultContent.ToolUseId);
            Assert.Contains("did not answer", toolResultContent.Text);
            Assert.Empty(chatSession.ClientToolCalls);
            Assert.Equal("toolu_01", Assert.IsType<ClientToolCallEvent>(Assert.Single(harnessEvents)).ToolUseId);
            Assert.Equal(ClientToolAnswer.Unknown, chatSession.Answer(new ToolResultContent("toolu_01", "late", false)));

            ClientTool clientTool_Long = new(toolDefinition, chatSession, null, TimeSpan.FromMinutes(2));
            Task<ToolResultContent> task_Closed = clientTool_Long.InvokeAsync(new ToolUseContent("toolu_02", "get_selection", "{}"));
            await WaitForClientToolCallAsync(chatSession, "toolu_02");

            Assert.True(chatSessionStore.Remove(chatSession.Id, chatSession.OwnerId));

            ToolResultContent toolResultContent_Closed = await task_Closed.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.True(toolResultContent_Closed.IsError);
            Assert.Contains("closed", toolResultContent_Closed.Text);
        }

        /// <summary>
        /// Tests that cancelling the turn while a <see cref="ClientTool"/> call waits throws <see cref="OperationCanceledException"/> and removes the call, so an answer after it is unknown.
        /// </summary>
        [Fact]
        public async Task ClientTool_Cancellation()
        {
            ChatSessionStore chatSessionStore = new(TimeSpan.FromHours(1), 5);
            ChatSession chatSession = ChatSession_Test(chatSessionStore);
            ClientTool clientTool = new(new ToolDefinition("get_selection", "Returns the selection.", "{\"type\":\"object\"}"), chatSession, null, TimeSpan.FromMinutes(2));

            using CancellationTokenSource cancellationTokenSource = new();
            Task<ToolResultContent> task = clientTool.InvokeAsync(new ToolUseContent("toolu_01", "get_selection", "{}"), cancellationTokenSource.Token);
            await WaitForClientToolCallAsync(chatSession, "toolu_01");

            await cancellationTokenSource.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            Assert.Empty(chatSession.ClientToolCalls);
            Assert.Equal(ClientToolAnswer.Unknown, chatSession.Answer(new ToolResultContent("toolu_01", "late", false)));
        }

        /// <summary>
        /// Tests that two parallel <see cref="ClientTool"/> calls answered in reverse order each get their own result, and that a second answer to the same call is <see cref="ClientToolAnswer.Answered"/>.
        /// </summary>
        [Fact]
        public async Task ClientTool_Parallel()
        {
            ChatSessionStore chatSessionStore = new(TimeSpan.FromHours(1), 5);
            ChatSession chatSession = ChatSession_Test(chatSessionStore);
            ClientTool clientTool = new(new ToolDefinition("move", "Moves the selection.", "{\"type\":\"object\"}"), chatSession, null, TimeSpan.FromMinutes(2));

            Task<ToolResultContent> task_First = clientTool.InvokeAsync(new ToolUseContent("toolu_01", "move", "{\"vector\":[0,0,1]}"));
            Task<ToolResultContent> task_Second = clientTool.InvokeAsync(new ToolUseContent("toolu_02", "move", "{\"vector\":[1,0,0]}"));
            await WaitForClientToolCallAsync(chatSession, "toolu_01");
            await WaitForClientToolCallAsync(chatSession, "toolu_02");

            Assert.Equal(ClientToolAnswer.Accepted, chatSession.Answer(new ToolResultContent("toolu_02", "second", false)));
            ToolResultContent toolResultContent_Second = await task_Second.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.False(task_First.IsCompleted);

            Assert.Equal(ClientToolAnswer.Accepted, chatSession.Answer(new ToolResultContent("toolu_01", "first", true)));
            ToolResultContent toolResultContent_First = await task_First.WaitAsync(TimeSpan.FromSeconds(1));

            Assert.Equal(("toolu_01", "first", true), (toolResultContent_First.ToolUseId, toolResultContent_First.Text, toolResultContent_First.IsError));
            Assert.Equal(("toolu_02", "second", false), (toolResultContent_Second.ToolUseId, toolResultContent_Second.Text, toolResultContent_Second.IsError));
            Assert.Equal(ClientToolAnswer.Answered, chatSession.Answer(new ToolResultContent("toolu_01", "again", false)));
        }
    }
}
