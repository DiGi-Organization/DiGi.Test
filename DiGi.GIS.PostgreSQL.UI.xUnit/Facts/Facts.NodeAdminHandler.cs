using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiGi.GIS.PostgreSQL.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Stands for the server behind the operator routes: it records every request and answers each route with what the fact gave it.
        /// </summary>
        private sealed class NodeAdminHandler : HttpMessageHandler
        {
            public List<(HttpMethod HttpMethod, string Uri, string? Key, string? Body)> Requests { get; } = [];

            public Dictionary<string, (HttpStatusCode HttpStatusCode, string Body)> Answers { get; } = [];

            public bool Unreachable { get; set; }

            public List<(HttpMethod HttpMethod, string Uri, string? Key, string? Body)> Posts => [.. Requests.Where(x => x.HttpMethod == HttpMethod.Post)];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string uri = request.RequestUri!.PathAndQuery.TrimStart('/');
                string? key = request.Headers.TryGetValues("key", out IEnumerable<string>? values) ? values.FirstOrDefault() : null;
                string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

                Requests.Add((request.Method, uri, key, body));

                if (Unreachable)
                {
                    throw new HttpRequestException("No route to host.");
                }

                (HttpStatusCode HttpStatusCode, string Body) answer = Answers.TryGetValue(request.RequestUri.AbsolutePath.TrimStart('/'), out (HttpStatusCode, string) value) ? value : (HttpStatusCode.NotFound, string.Empty);

                return new HttpResponseMessage(answer.HttpStatusCode)
                {
                    Content = new StringContent(answer.Body, Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
