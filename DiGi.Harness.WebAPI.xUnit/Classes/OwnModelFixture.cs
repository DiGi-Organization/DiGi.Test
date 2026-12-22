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
    /// A stand-in for everything the routes about a user's own models talk to: the user service at <c>https://user.test</c>, the model service at <c>https://api.service.test/v1</c>, the server secrets and the host.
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
            return new HarnessConfiguration(enabled, null, [], 4, 1000, 30, null, [userProvider, userProvider_Http]);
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

            return new HarnessChatController(HarnessConfiguration(enabled), new ChatSessionStore(TimeSpan.FromMinutes(5), 5), harnessHost ?? this, this, timeProvider ?? TimeProvider.System, RequestLimitStore)
            {
                ControllerContext = new ControllerContext { HttpContext = defaultHttpContext },
            };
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
            return Task.FromResult<IReadOnlyList<ITool>>([]);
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

                if (url.StartsWith("https://api.service.test/", StringComparison.Ordinal))
                {
                    await Task.Delay(fixture.ServiceDelay, cancellationToken);
                    Assert.True(fixture.ServiceAnswers.Count != 0, "Unexpected request to the model service.");
                    (HttpStatusCode httpStatusCode, string body, string mediaType) = fixture.ServiceAnswers.Dequeue();
                    return Response(httpStatusCode, body, mediaType);
                }

                return url switch
                {
                    "https://user.test/user/session" => Response(HttpStatusCode.OK, new JsonObject { ["email"] = Account, ["authTime"] = fixture.AuthTime.ToString("O") }.ToJsonString()),
                    "https://user.test/user/models" => Response(HttpStatusCode.OK, new JsonArray(new JsonObject { ["Id"] = fixture.Id.ToString("D"), ["Kind"] = 1, ["Provider"] = "service", ["Model"] = "model-x" }).ToJsonString()),
                    _ when url.EndsWith("/secret", StringComparison.Ordinal) => Response(HttpStatusCode.OK, fixture.SealedKey),
                    _ when url.EndsWith("/status", StringComparison.Ordinal) => Response(HttpStatusCode.OK, "{}"),
                    _ => Response(HttpStatusCode.NotFound, "{}"),
                };

                static HttpResponseMessage Response(HttpStatusCode httpStatusCode, string body, string mediaType = "application/json")
                {
                    return new HttpResponseMessage(httpStatusCode) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
                }
            }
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
