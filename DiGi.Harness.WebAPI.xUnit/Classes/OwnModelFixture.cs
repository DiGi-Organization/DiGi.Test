using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using DiGi.Harness.Interfaces;
using DiGi.Harness.WebAPI.Classes;
using DiGi.Harness.WebAPI.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DiGi.Harness.WebAPI.xUnit
{
    /// <summary>
    /// A stand-in for everything the own-model routes and the chat of such a host talk to: the user service at <c>https://user.test</c>, the user's model service at <c>https://api.service.test/v1</c>, the operator's model at <c>https://api.digi.test/v1</c>, the server secrets and the host.
    /// </summary>
    public sealed class OwnModelFixture : IHttpClientFactory, IHarnessHost, IHarnessModelHost, IDisposable
    {
        /// <summary>The account of the signed-in user.</summary>
        public const string Account = "user@example.test";

        /// <summary>The user's key at the model service.</summary>
        public const string Key = "sk-test-123456789";

        private readonly Handler handler;
        private readonly string directory;
        private readonly string? environmentVariable;

        /// <summary>
        /// Writes a secrets file, points <c>DIGI_MODEL_KEYS_PATH</c> at it and seals <see cref="Key"/> for the one connection.
        /// </summary>
        public OwnModelFixture()
        {
            handler = new Handler(this);
            directory = Directory.CreateTempSubdirectory("digi-own-models-").FullName;
            string path = Path.Combine(directory, "ModelKeys.json");
            File.WriteAllText(path, $$"""{"Secrets":[{"Version":1,"Secret":"{{System.Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}}"}]}""");

            environmentVariable = Environment.GetEnvironmentVariable(Harness.Constants.ModelKey.EnvironmentVariableName);
            Environment.SetEnvironmentVariable(Harness.Constants.ModelKey.EnvironmentVariableName, path);
            SealFor(Account);
        }

        /// <summary>The setting of the account: 3 is all models, 2 own models, 1 off; null makes the route fail.</summary>
        public int? AssistantAccess { get; set; } = 3;

        /// <summary>The account's limits by key. A removed key is missing from the answer.</summary>
        public Dictionary<string, long> Limits { get; } = new()
        {
            ["assistant.messagesPerHour"] = 60,
            ["assistant.messagesPerDay"] = 100,
            ["assistant.tokensPerDay"] = 100000,
            ["assistant.ownMessagesPerDay"] = 200,
        };

        /// <summary>Today's use of the operator's models, as (messages, tokens). The usage route adds to it.</summary>
        public (long Messages, long Tokens) Usage { get; set; }

        /// <summary>Today's use of own models, as (messages, tokens). The usage route adds to it.</summary>
        public (long Messages, long Tokens) Usage_Own { get; set; }

        /// <summary>Whether the route that counts use fails.</summary>
        public bool UsageFails { get; set; }

        /// <summary>Messages added by somebody else between the reading of the limits and the count of this message.</summary>
        public long UsageRace { get; set; }

        /// <summary>Whether the one connection is still in the list.</summary>
        public bool ModelListed { get; set; } = true;

        /// <summary>The service of the one connection.</summary>
        public string ModelService { get; set; } = "service";

        /// <summary>The machine of the one connection when it is a model on a computer; null for a cloud service.</summary>
        public Guid? ModelNodeId { get; set; }

        /// <summary>Whether the user service fails to list the connections.</summary>
        public bool ModelsFail { get; set; }

        /// <summary>The model name of the one connection.</summary>
        public string ModelName { get; set; } = "model-x";

        /// <summary>The name the user gave the one connection.</summary>
        public string ConnectionName { get; set; } = "Mine";

        /// <summary>Whether the one connection is the account's default.</summary>
        public bool ModelIsDefault { get; set; }

        /// <summary>The stored test result of the one connection: 1 works, 2 chat only.</summary>
        public int ModelTestResult { get; set; } = 1;

        /// <summary>The server tools the host offers.</summary>
        public List<ITool> Tools { get; } = [];

        /// <summary>The chat sessions; one store per fixture, so a session carries over between controllers.</summary>
        public ChatSessionStore ChatSessionStore { get; } = new(TimeSpan.FromMinutes(5), 50);

        /// <summary>The identifier of the one connection.</summary>
        public Guid Id { get; } = Guid.NewGuid();

        /// <summary>The signed-in user, or null for nobody.</summary>
        public HarnessUser? HarnessUser { get; set; } = new(Account, Account, "session-token");

        /// <summary>When the password was last entered.</summary>
        public DateTimeOffset AuthTime { get; set; } = DateTimeOffset.UtcNow.AddMinutes(-5);

        /// <summary>The encrypted key the user service holds, as its secret route answers it.</summary>
        public string SealedKey { get; private set; } = string.Empty;

        /// <summary>The answers of the model service, in order.</summary>
        public Queue<(HttpStatusCode StatusCode, string Body, string MediaType)> ServiceAnswers { get; } = new();

        /// <summary>How long the model service takes before every answer.</summary>
        public TimeSpan ServiceDelay { get; set; } = TimeSpan.Zero;

        /// <summary>Every request sent, as (method, address, body).</summary>
        public List<(string Method, string Url, string? Body)> Requests { get; } = [];

        /// <summary>The bodies posted to the status route of the connection.</summary>
        public List<string?> StatusBodies => [.. Requests.Where(x => x.Url.EndsWith("/status", StringComparison.Ordinal)).Select(x => x.Body)];

        /// <inheritdoc/>
        public Uri UserWebAPIUri { get; } = new("https://user.test");

        /// <summary>The counts of the limited routes; one per fixture, so a limit carries over between controllers.</summary>
        public RequestLimitStore RequestLimitStore { get; } = new();

        /// <summary>The configuration: one service on <c>https</c>, one on <c>http</c> that must not be offered.</summary>
        public static HarnessConfiguration HarnessConfiguration(bool enabled = true)
        {
            UserProvider userProvider = new("service", "Service", Protocol.OpenAI, "https://api.service.test/v1", "https://service.test/keys", 0, false);
            UserProvider userProvider_Http = new("plain", "Plain", Protocol.OpenAI, "http://plain.test/v1", null, 0, false);
            // The operator's model, at an address of its own so a call to it cannot be mistaken for one to the user's service.
            ProviderConfiguration providerConfiguration = new("digi", "DiGi model", Protocol.OpenAI, "https://api.digi.test/v1", "model-digi", "sk-digi-000000000", null, 1000, null, false, false, false, true);
            return new HarnessConfiguration(enabled, "digi", [providerConfiguration], 4, 1000, 30, null, [userProvider, userProvider_Http]);
        }

        /// <summary>Stores <see cref="Key"/> sealed for an account; another account's one does not open.</summary>
        public void SealFor(string account)
        {
            EncryptedModelKey encryptedModelKey = Harness.Create.EncryptedModelKey(Harness.Create.ModelKeySecrets(), Key, account, Id, "service")!;
            SealedKey = new JsonObject { ["Encrypted"] = encryptedModelKey.Encrypted, ["Nonce"] = encryptedModelKey.Nonce, ["Version"] = encryptedModelKey.Version }.ToJsonString();
        }

        /// <summary>A controller for one request.</summary>
        /// <param name="body">The request body, or null.</param>
        /// <param name="contentType">The content type of the request, or null for none.</param>
        /// <param name="harnessHost">The host; the fixture itself when null.</param>
        /// <param name="enabled">Whether the harness is enabled.</param>
        /// <param name="timeProvider">The clock; the system's when null.</param>
        public HarnessChatController Controller(string? body = null, string? contentType = "application/json", IHarnessHost? harnessHost = null, bool enabled = true, TimeProvider? timeProvider = null)
        {
            DefaultHttpContext defaultHttpContext = new();
            defaultHttpContext.Response.Body = new MemoryStream();
            defaultHttpContext.Request.ContentType = contentType;
            if (body is not null)
            {
                defaultHttpContext.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            }

            return new HarnessChatController(HarnessConfiguration(enabled), ChatSessionStore, harnessHost ?? this, this, timeProvider ?? TimeProvider.System, RequestLimitStore)
            {
                ControllerContext = new ControllerContext { HttpContext = defaultHttpContext },
            };
        }

        /// <summary>Adds a newer server secret, as after the secrets were renewed.</summary>
        public void AddSecret()
        {
            string path = Path.Combine(directory, "ModelKeys.json");
            JsonObject jsonObject = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            jsonObject["Secrets"]!.AsArray().Add(new JsonObject { ["Version"] = 2, ["Secret"] = System.Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) });
            File.WriteAllText(path, jsonObject.ToJsonString());
        }

        /// <summary>A streamed text answer of a model that used 10 input and 5 output tokens.</summary>
        public static (HttpStatusCode StatusCode, string Body, string MediaType) TextAnswer(string text = "Hello")
        {
            return (HttpStatusCode.OK, "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"" + text + "\"}}]}\n\ndata: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5}}\n\ndata: [DONE]\n\n", "text/event-stream");
        }

        /// <summary>A streamed answer that asks for a tool and used 10 input and 5 output tokens.</summary>
        public static (HttpStatusCode StatusCode, string Body, string MediaType) ToolAnswer(string name = "connection_test")
        {
            return (HttpStatusCode.OK, "data: {\"choices\":[{\"index\":0,\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"" + name + "\",\"arguments\":\"{}\"}}]}}]}\n\ndata: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\ndata: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5}}\n\ndata: [DONE]\n\n", "text/event-stream");
        }

        /// <summary>What a controller wrote to the response body itself, as it does when a test takes long.</summary>
        public static string Written(HarnessChatController harnessChatController)
        {
            return Encoding.UTF8.GetString(((MemoryStream)harnessChatController.HttpContext.Response.Body).ToArray());
        }

        /// <inheritdoc/>
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(handler, false);
        }

        /// <inheritdoc/>
        public Task<HarnessUser?> UserAsync(HttpContext httpContext, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(HarnessUser);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<ITool>> ToolsAsync(HttpContext httpContext, HarnessUser harnessUser, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ITool>>([.. Tools]);
        }

        /// <inheritdoc/>
        public Task<string?> SystemPromptAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<string?>("Test prompt.");
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Environment.SetEnvironmentVariable(Harness.Constants.ModelKey.EnvironmentVariableName, environmentVariable);
            handler.Dispose();
            Directory.Delete(directory, true);
        }

        private sealed class Handler : HttpMessageHandler
        {
            private readonly OwnModelFixture fixture;

            public Handler(OwnModelFixture fixture)
            {
                this.fixture = fixture;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string url = request.RequestUri!.AbsoluteUri;
                fixture.Requests.Add((request.Method.Method, url, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));

                if (url.StartsWith("https://api.service.test/", StringComparison.Ordinal) || url.StartsWith("https://api.digi.test/", StringComparison.Ordinal))
                {
                    await Task.Delay(fixture.ServiceDelay, cancellationToken);
                    Assert.True(fixture.ServiceAnswers.Count != 0, "Unexpected request to the model service.");
                    (HttpStatusCode httpStatusCode, string body, string mediaType) = fixture.ServiceAnswers.Dequeue();
                    return Response(httpStatusCode, body, mediaType);
                }

                return url switch
                {
                    "https://user.test/user/session" => Response(HttpStatusCode.OK, new JsonObject { ["email"] = Account, ["authTime"] = fixture.AuthTime.ToString("O") }.ToJsonString()),
                    "https://user.test/user/models" => fixture.ModelsFail ? Response(HttpStatusCode.ServiceUnavailable, "{}") : Response(HttpStatusCode.OK, Models()),
                    "https://user.test/user/assistantaccess" => fixture.AssistantAccess is int assistantAccess ? Response(HttpStatusCode.OK, new JsonObject { ["AssistantAccess"] = assistantAccess }.ToJsonString()) : Response(HttpStatusCode.InternalServerError, "{}"),
                    "https://user.test/user/assistant/settings" => Response(HttpStatusCode.OK, Settings()),
                    "https://user.test/user/assistant/usage" => Count(fixture.Requests[^1].Body!),
                    _ when url.EndsWith("/secret", StringComparison.Ordinal) => Response(HttpStatusCode.OK, fixture.SealedKey),
                    _ when url.EndsWith("/status", StringComparison.Ordinal) => Response(HttpStatusCode.OK, "{}"),
                    _ => Response(HttpStatusCode.NotFound, "{}"),
                };

                string Models()
                {
                    JsonArray jsonArray = [];
                    if (fixture.ModelListed)
                    {
                        jsonArray.Add(new JsonObject { ["Id"] = fixture.Id.ToString("D"), ["Kind"] = fixture.ModelNodeId is null ? 1 : 2, ["NodeId"] = fixture.ModelNodeId?.ToString("D"), ["Name"] = fixture.ConnectionName, ["Provider"] = fixture.ModelNodeId is null ? fixture.ModelService : null, ["Model"] = fixture.ModelName, ["IsDefault"] = fixture.ModelIsDefault, ["TestResult"] = fixture.ModelTestResult });
                    }

                    return jsonArray.ToJsonString();
                }

                string Settings()
                {
                    JsonArray jsonArray = [.. fixture.Limits.Select(x => (JsonNode?)new JsonObject { ["Key"] = x.Key, ["Value"] = x.Value })];
                    JsonArray jsonArray_Usage =
                    [
                        new JsonObject { ["OwnModel"] = true, ["Messages"] = fixture.Usage_Own.Messages, ["Tokens"] = fixture.Usage_Own.Tokens },
                        new JsonObject { ["OwnModel"] = false, ["Messages"] = fixture.Usage.Messages, ["Tokens"] = fixture.Usage.Tokens },
                    ];

                    return new JsonObject { ["Settings"] = jsonArray, ["Usage"] = jsonArray_Usage }.ToJsonString();
                }

                HttpResponseMessage Count(string body)
                {
                    if (fixture.UsageFails)
                    {
                        return Response(HttpStatusCode.ServiceUnavailable, "{}");
                    }

                    JsonObject jsonObject = JsonNode.Parse(body)!.AsObject();
                    bool ownModel = jsonObject["OwnModel"]!.GetValue<bool>();
                    (long messages, long tokens) = ownModel ? fixture.Usage_Own : fixture.Usage;
                    long added = jsonObject["Messages"]!.GetValue<long>();
                    messages += added + (added > 0 ? fixture.UsageRace : 0);
                    tokens += jsonObject["Tokens"]!.GetValue<long>();
                    if (ownModel)
                    {
                        fixture.Usage_Own = (messages, tokens);
                    }
                    else
                    {
                        fixture.Usage = (messages, tokens);
                    }

                    return Response(HttpStatusCode.OK, new JsonObject { ["OwnModel"] = ownModel, ["Messages"] = messages, ["Tokens"] = tokens }.ToJsonString());
                }

                static HttpResponseMessage Response(HttpStatusCode httpStatusCode, string body, string mediaType = "application/json")
                {
                    return new HttpResponseMessage(httpStatusCode) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
                }
            }
        }
    }

    /// <summary>
    /// A server tool named <c>own_tool</c> that answers nothing.
    /// </summary>
    public sealed class OwnModelTool : ITool
    {
        /// <inheritdoc/>
        public ToolDefinition ToolDefinition { get; } = new("own_tool", "A tool of the host.", "{\"type\":\"object\",\"properties\":{}}");

        /// <inheritdoc/>
        public Task<ToolResultContent> InvokeAsync(ToolUseContent toolUseContent, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ToolResultContent(toolUseContent.Id ?? string.Empty, string.Empty, false));
        }
    }

    /// <summary>
    /// A clock whose timers run a hundred times faster, so a wait of seconds takes hundredths.
    /// </summary>
    public sealed class FastTimeProvider : TimeProvider
    {
        /// <inheritdoc/>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            return base.CreateTimer(callback, state, Fast(dueTime), Fast(period));

            static TimeSpan Fast(TimeSpan timeSpan)
            {
                return timeSpan == Timeout.InfiniteTimeSpan ? timeSpan : timeSpan / 100;
            }
        }
    }
}
