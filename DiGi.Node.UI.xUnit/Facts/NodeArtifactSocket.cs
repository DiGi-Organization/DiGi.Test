using DiGi.Node.UI.Classes;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.Node.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Verifies over a real connection that a refusal is read before the part is sent, so it does not look like a lost network. Without <c>Expect: 100-continue</c> the closed connection hides it.
        /// </summary>
        [Fact]
        public async Task NodeArtifactSocket_EarlyRefusalIsRead()
        {
            (NodeWebAPIResult<NodeTransfer> nodeWebAPIResult, long received) = await PartOverSocketAsync(new MemoryStream(RandomBytes(8 * 1022 * 1024)), TimeSpan.FromSeconds(5), async (networkStream, cancellationToken) =>
            {
                await networkStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), cancellationToken);
                return 0;
            });

            Assert.Equal(401, nodeWebAPIResult.StatusCode);
            Assert.Equal(0, received);
        }

        /// <summary>
        /// Verifies over a real connection that a part which takes twice the stall time is sent in full, because its bytes keep moving, and that one that stops is given up.
        /// </summary>
        [Fact]
        public async Task NodeArtifactSocket_SlowPartIsSentAndAStallEnds()
        {
            (NodeWebAPIResult<NodeTransfer> nodeWebAPIResult, long received) = await PartOverSocketAsync(new SlowStream(RandomBytes(8 * 1024), Timeout.Infinite), TimeSpan.FromMilliseconds(400), ReceiveAsync);
            Assert.Equal(204, nodeWebAPIResult.StatusCode);
            Assert.Equal(8 * 1024, nodeWebAPIResult.Value!.Length);
            Assert.Equal(8 * 1024, received);

            (nodeWebAPIResult, _) = await PartOverSocketAsync(new SlowStream(RandomBytes(8 * 1024), 2 * 1024), TimeSpan.FromMilliseconds(400), ReceiveAsync);
            Assert.Equal(0, nodeWebAPIResult.StatusCode);

            static async Task<long> ReceiveAsync(NetworkStream networkStream, CancellationToken cancellationToken)
            {
                await networkStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"), cancellationToken);
                byte[] bytes = new byte[4096];
                long result = 0;
                while (result < 8 * 1024)
                {
                    int count = await networkStream.ReadAsync(bytes, cancellationToken);
                    if (count == 0)
                    {
                        return result;
                    }

                    result += count;
                }

                await networkStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"), cancellationToken);
                return result;
            }
        }

        /// <summary>
        /// Verifies that the client of the packages and artifacts has no time limit of its own: the default of 100 seconds would end every part that takes longer.
        /// </summary>
        [Fact]
        public void NodeArtifactSocket_ClientHasNoTimeLimit()
        {
            string dataDirectory = NewNodeDirectory();
            using HttpClientScope httpClientScope = new();
            using NodeSession nodeSession = new(new MemoryNodeKeyStore(), httpClientScope.NodeWebAPIClient, Path.Combine(dataDirectory, "identity.json"));
            using (WindowsNodeWorkerHost windowsNodeWorkerHost = DiGi.Node.UI.Create.WindowsNodeWorkerHost(dataDirectory, dataDirectory, nodeSession, () => new NodeSettingOptions()))
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, windowsNodeWorkerHost.HttpClient?.Timeout);
            }

            DiGi.Node.UI.Modify.TryDeleteDirectory(dataDirectory, 50);
        }

        // Sends one part to a socket that reads the headers and leaves the rest to func, which returns how many bytes of the body it took.
        private static async Task<(NodeWebAPIResult<NodeTransfer> NodeWebAPIResult, long Received)> PartOverSocketAsync(Stream stream, TimeSpan stall, Func<NetworkStream, CancellationToken, Task<long>> func)
        {
            using CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromSeconds(30));
            using TcpListener tcpListener = new(IPAddress.Loopback, 0);
            tcpListener.Start();
            Task<long> task = AnswerAsync();

            using HttpClient httpClient = new() { BaseAddress = new Uri($"http://127.0.0.1:{((IPEndPoint)tcpListener.LocalEndpoint).Port}/"), Timeout = Timeout.InfiniteTimeSpan };
            NodeWebAPIResult<NodeTransfer> result = await new NodeWebAPIClient(httpClient, "0.1.0", stall).UploadArtifactPartAsync(Guid.NewGuid(), Guid.NewGuid(), 1, stream, "token", cancellationTokenSource.Token);
            await stream.DisposeAsync();

            return (result, await task);

            async Task<long> AnswerAsync()
            {
                using TcpClient tcpClient = await tcpListener.AcceptTcpClientAsync(cancellationTokenSource.Token);
                await using NetworkStream networkStream = tcpClient.GetStream();

                StringBuilder stringBuilder = new();
                byte[] bytes = new byte[1];
                while (!stringBuilder.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await networkStream.ReadAsync(bytes, cancellationTokenSource.Token) == 1)
                {
                    stringBuilder.Append((char)bytes[0]);
                }

                try
                {
                    return await func(networkStream, cancellationTokenSource.Token);
                }
                catch (IOException)
                {
                    // The client gave up.
                    return -1;
                }
            }
        }

        /// <summary>
        /// Gives 1 KiB every 100 ms, and nothing more from a position on.
        /// </summary>
        private sealed class SlowStream : MemoryStream
        {
            private readonly int silentFrom;

            public SlowStream(byte[] bytes, int silentFrom)
                : base(bytes)
            {
                this.silentFrom = silentFrom;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(silentFrom >= 0 && Position >= silentFrom ? Timeout.Infinite : 100, cancellationToken);
                return await base.ReadAsync(buffer[..Math.Min(buffer.Length, 1024)], cancellationToken);
            }
        }
    }
}
