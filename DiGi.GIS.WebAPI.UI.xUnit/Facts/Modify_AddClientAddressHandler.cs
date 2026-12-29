using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DiGi.GIS.WebAPI.UI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the default HTTP client names the visitor's address in <c>X-DiGi-Client-IP</c> on calls to the <c>gis/</c> routes of the GIS Web API, and on nothing else (DiGi-Organization/DiGi.GIS.WebAPI#117).
        /// <para>The address is the <c>CF-Connecting-IP</c> the host received, or the connection's address without one. A value already on the request is replaced, another host or another path gets no header, a named client is left alone, and a call outside a visitor's request names nobody.</para>
        /// </summary>
        [Fact]
        public async Task Modify_AddClientAddressHandler()
        {
            const string headerName = "X-DiGi-Client-IP";

            List<string?> values = [];
            ClientAddressCaptureHandler clientAddressCaptureHandler = new(request => values.Add(request.Headers.TryGetValues(headerName, out IEnumerable<string>? headerValues) ? string.Join(",", headerValues) : null));

            ServiceCollection serviceCollection = new();
            serviceCollection.AddHttpClient();
            Modify.AddClientAddressHandler(serviceCollection);
            serviceCollection.ConfigureHttpClientDefaults(httpClientBuilder => httpClientBuilder.ConfigurePrimaryHttpMessageHandler(() => clientAddressCaptureHandler));

            using ServiceProvider serviceProvider = serviceCollection.BuildServiceProvider();
            IHttpClientFactory httpClientFactory = serviceProvider.GetRequiredService<IHttpClientFactory>();
            IHttpContextAccessor httpContextAccessor = serviceProvider.GetRequiredService<IHttpContextAccessor>();

            async Task<string?> SentAsync(string requestUri, string? name = null, string? presented = null)
            {
                HttpClient httpClient = name is null ? httpClientFactory.CreateClient() : httpClientFactory.CreateClient(name);
                using HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, requestUri);
                if (presented is not null)
                {
                    httpRequestMessage.Headers.TryAddWithoutValidation(headerName, presented);
                }

                using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);
                return values.Last();
            }

            const string uri_GIS = "https://api.digiproject.uk/gis/building2d/itembyid?id=1";

            // Behind Cloudflare: the visitor's address, not the connection's.
            DefaultHttpContext defaultHttpContext = new();
            defaultHttpContext.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
            defaultHttpContext.Request.Headers["CF-Connecting-IP"] = "203.0.113.7";
            defaultHttpContext.Request.Headers[headerName] = "198.51.100.9";
            httpContextAccessor.HttpContext = defaultHttpContext;

            Assert.Equal("203.0.113.7", await SentAsync(uri_GIS));
            Assert.Equal("203.0.113.7", await SentAsync(uri_GIS, presented: "198.51.100.9"));

            // Only the gis/ routes of the GIS Web API, over its own scheme, on the default client.
            Assert.Null(await SentAsync("https://api.digiproject.uk/user/me"));
            Assert.Null(await SentAsync("https://example.com/gis/building2d/itembyid?id=1"));
            Assert.Null(await SentAsync("http://api.digiproject.uk/gis/building2d/itembyid?id=1"));
            Assert.Null(await SentAsync(uri_GIS, name: "relay"));

            // Without Cloudflare: the connection's address, an IPv4-mapped one in its plain form.
            DefaultHttpContext defaultHttpContext_Direct = new();
            defaultHttpContext_Direct.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:192.0.2.5");
            httpContextAccessor.HttpContext = defaultHttpContext_Direct;

            Assert.Equal("192.0.2.5", await SentAsync(uri_GIS));

            // A background job serves no visitor.
            httpContextAccessor.HttpContext = null;

            Assert.Null(await SentAsync(uri_GIS, presented: "198.51.100.9"));
        }

        private sealed class ClientAddressCaptureHandler(System.Action<HttpRequestMessage> action) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                action(request);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }
        }
    }
}
