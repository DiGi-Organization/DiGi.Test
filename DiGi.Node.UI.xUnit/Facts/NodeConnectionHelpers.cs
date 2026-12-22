using DiGi.Node.Classes;
using DiGi.Node.Enums;
using DiGi.Node.UI.Classes;
using DiGi.Node.UI.Interfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// A clock a fact moves by hand.
        /// </summary>
        private sealed class NodeTestClock : TimeProvider
        {
            public NodeTestClock(DateTimeOffset? utcNow = null)
            {
                UtcNow = utcNow ?? DateTimeOffset.UtcNow;
            }

            public DateTimeOffset UtcNow { get; set; }

            public override DateTimeOffset GetUtcNow()
            {
                return UtcNow;
            }
        }

        /// <summary>
        /// Node keys held in memory: real ECDSA P-256 keys, so the server can verify their signatures. A name in <see cref="Unopenable"/> stays in the storage but cannot be opened.
        /// </summary>
        private sealed class MemoryNodeKeyStore : INodeKeyStore
        {
            private readonly Dictionary<string, ECDsa> keys = [];

            public List<string> Deleted { get; } = [];

            /// <summary>Called with the name and the public key just before a key is removed.</summary>
            public Action<string, string>? Deleting { get; set; }

            public List<string> Names => [.. keys.Keys.Order(StringComparer.Ordinal)];

            public HashSet<string> Unopenable { get; } = [];

            public INodeKey? Create(string? name)
            {
                if (string.IsNullOrWhiteSpace(name) || keys.ContainsKey(name))
                {
                    return null;
                }

                keys[name] = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                return new MemoryNodeKey(name, keys[name]);
            }

            public bool Delete(string? name)
            {
                if (!string.IsNullOrWhiteSpace(name) && keys.TryGetValue(name, out ECDsa? eCDsa))
                {
                    Deleting?.Invoke(name, PublicKey(name)!);
                    keys.Remove(name);
                    eCDsa.Dispose();
                    Deleted.Add(name);
                    Unopenable.Remove(name);
                }

                return true;
            }

            public INodeKey? Open(string? name)
            {
                return string.IsNullOrWhiteSpace(name) || Unopenable.Contains(name) || !keys.TryGetValue(name, out ECDsa? eCDsa) ? null : new MemoryNodeKey(name, eCDsa);
            }

            public string? PublicKey(string? name)
            {
                return name is not null && keys.TryGetValue(name, out ECDsa? eCDsa) ? System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo()) : null;
            }
        }

        /// <summary>
        /// One open handle of a key of <see cref="MemoryNodeKeyStore"/>.
        /// </summary>
        private sealed class MemoryNodeKey : INodeKey
        {
            private readonly ECDsa eCDsa;

            public MemoryNodeKey(string name, ECDsa eCDsa)
            {
                Name = name;
                this.eCDsa = eCDsa;
                PublicKey = System.Convert.ToBase64String(eCDsa.ExportSubjectPublicKeyInfo());
            }

            public NodeKeyKind KeyKind => NodeKeyKind.Software;

            public string Name { get; }

            public string PublicKey { get; }

            public void Dispose()
            {
            }

            public byte[]? Sign(byte[]? bytes)
            {
                return bytes is null ? null : eCDsa.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
        }

        /// <summary>
        /// The network between the tray and the server: records the routes and fails one request, either before it reaches the server or after the server handled it (the answer is lost).
        /// </summary>
        private sealed class NodeFaultHandler : DelegatingHandler
        {
            private int? faultAt;

            private bool loseAnswer;

            public NodeFaultHandler(HttpMessageHandler httpMessageHandler)
                : base(httpMessageHandler)
            {
            }

            public bool Faulted { get; private set; }

            /// <summary>Answers in place of the server when it gives a response.</summary>
            public Func<HttpRequestMessage, string, HttpResponseMessage?>? Override { get; set; }

            public List<string> Routes { get; } = [];

            /// <summary>The body of every request, in the order of <see cref="Routes"/>.</summary>
            public List<string> Bodies { get; } = [];

            /// <summary>Fails the request this many places from now (0 is the next one).</summary>
            public void Fail(int offset, bool loseAnswer)
            {
                faultAt = Routes.Count + offset;
                this.loseAnswer = loseAnswer;
                Faulted = false;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string route = request.RequestUri!.AbsolutePath.TrimStart('/');
                int index = Routes.Count;
                Routes.Add(route);
                Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));

                if (Override?.Invoke(request, route) is HttpResponseMessage httpResponseMessage_Override)
                {
                    return httpResponseMessage_Override;
                }

                if (index == faultAt && !loseAnswer)
                {
                    Faulted = true;
                    throw new HttpRequestException("The request did not reach the server.");
                }

                HttpResponseMessage httpResponseMessage = await base.SendAsync(request, cancellationToken);
                if (index == faultAt)
                {
                    Faulted = true;
                    httpResponseMessage.Dispose();
                    throw new HttpRequestException("The answer was lost.");
                }

                return httpResponseMessage;
            }
        }

        /// <summary>
        /// A handler that answers from a function, with no server and no network.
        /// </summary>
        private sealed class StubNodeHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> func;

            public StubNodeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> func)
            {
                this.func = (httpRequestMessage, route, cancellationToken) => Task.FromResult(func(httpRequestMessage, route));
            }

            public StubNodeHandler(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> func)
            {
                this.func = func;
            }

            public List<string> Routes { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string route = request.RequestUri!.AbsolutePath.TrimStart('/');
                Routes.Add(route);
                return func(request, route, cancellationToken);
            }
        }

        /// <summary>
        /// The answers of the session and rotation routes, each set by the fact.
        /// </summary>
        private sealed class StubNodeServer
        {
            private int sessions;

            public TimeSpan? RetryAfter { get; set; }

            public int RotateStatus { get; set; } = 503;

            public int Status { get; set; } = 200;

            public HttpResponseMessage Answer(HttpRequestMessage httpRequestMessage, string route)
            {
                if (Status == 426)
                {
                    return JsonAnswer(426, new NodeUpdateRequiredResult(DiGi.Node.Constants.NodeErrorCode.UpdateRequired, "Update.", "9.9.9"));
                }

                if (Status != 200)
                {
                    return JsonAnswer(Status, new NodeErrorResult(null, "No."), RetryAfter);
                }

                return route switch
                {
                    "node/session/challenge" => JsonAnswer(200, new NodeSessionChallengeResult("challenge", 60)),
                    "node/session" => JsonAnswer(200, new NodeSessionResult("digi_node_" + ++sessions, 3600)),
                    "node/key/rotate" => JsonAnswer(RotateStatus, new NodeErrorResult(null, "No.")),
                    _ => JsonAnswer(404, new NodeErrorResult(null, "No."))
                };
            }
        }

        private static NodeWebAPIClient ClientOf(HttpMessageHandler httpMessageHandler, TimeSpan? timeout = null)
        {
            HttpClient httpClient = new(httpMessageHandler) { BaseAddress = new Uri("http://localhost/") };
            return new NodeWebAPIClient(httpClient, "0.1.0", timeout);
        }

        private static HttpResponseMessage JsonAnswer(int statusCode, DiGi.Core.Interfaces.ISerializableObject serializableObject, TimeSpan? retryAfter = null)
        {
            HttpResponseMessage result = new((HttpStatusCode)statusCode)
            {
                Content = new StringContent(Core.Convert.ToSystem_String(serializableObject)!, Encoding.UTF8, "application/json")
            };

            if (retryAfter is TimeSpan timeSpan)
            {
                result.Headers.RetryAfter = new(timeSpan);
            }

            return result;
        }

        private static string NewNodeDirectory()
        {
            string result = Path.Combine(Path.GetTempPath(), "DiGi.Node.UI.xUnit_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(result);
            return result;
        }

        private static NodeIdentity ReadNodeIdentity(string path)
        {
            NodeIdentity? result = DiGi.Node.UI.Create.NodeIdentity(path);
            Assert.NotNull(result);
            return result;
        }
    }
}
