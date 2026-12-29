using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;

namespace DiGi.Harness.WebAPI.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that the model client registered by <see cref="Modify.InitializeAsync(IServiceCollection)"/> does not follow a redirect: .NET would pass the <c>x-api-key</c> header and, for a 307, the whole conversation on to the other address. The second server must receive nothing, and the turn reports the redirect as an error.
        /// </summary>
        [Fact]
        public async Task InitializeAsync_NoRedirect()
        {
            int count = 0;
            await using WebApplication webApplication_Target = WebApplication.CreateSlimBuilder().Build();
            webApplication_Target.Urls.Add("http://127.0.0.1:0");
            webApplication_Target.Run(httpContext =>
            {
                Interlocked.Increment(ref count);
                return Task.CompletedTask;
            });
            await webApplication_Target.StartAsync();

            string location = string.Concat(webApplication_Target.Urls.First(), "/v1/messages");
            await using WebApplication webApplication_Provider = WebApplication.CreateSlimBuilder().Build();
            webApplication_Provider.Urls.Add("http://127.0.0.1:0");
            webApplication_Provider.Run(httpContext =>
            {
                httpContext.Response.StatusCode = StatusCodes.Status307TemporaryRedirect;
                httpContext.Response.Headers.Location = location;
                return Task.CompletedTask;
            });
            await webApplication_Provider.StartAsync();

            ServiceCollection serviceCollection = new();
            await Modify.InitializeAsync(serviceCollection);
            await using ServiceProvider serviceProvider = serviceCollection.BuildServiceProvider();
            using HttpClient httpClient = serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(Constants.Default.HttpClientName);

            ProviderConfiguration providerConfiguration = new("anthropic", null, Protocol.Anthropic, webApplication_Provider.Urls.First(), "claude-opus-5-5", "sk-secret-key-0123456789", null, 1000, null, false, false, false, true);
            CompletionResult completionResult = await httpClient.CompleteAsync(providerConfiguration, new JsonObject { ["messages"] = "conversation" }, null, null);

            Assert.Equal(0, count);
            Assert.Equal(ErrorCategory.UpstreamFault, completionResult.ErrorCategory);
            Assert.Contains("307", completionResult.ErrorMessage);
        }
    }
}
