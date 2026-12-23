using DiGi.Node.Classes;
using DiGi.Node.DevelopmentServer.Classes;
using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DiGi.Node.DevelopmentServer
{
    public static partial class Query
    {
        /// <summary>
        /// Sends a request to the running server as its account.
        /// </summary>
        /// <param name="developmentServerState">The keys and the port.</param>
        /// <param name="httpMethod">The method.</param>
        /// <param name="path">The path with its query.</param>
        /// <param name="json">The body, or null for none.</param>
        /// <returns>The answer. A refusal throws with the message of the server.</returns>
        public static async Task<JsonObject> SendAsync(DevelopmentServerState developmentServerState, HttpMethod httpMethod, string path, string? json = null)
        {
            using HttpClient httpClient = new() { BaseAddress = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://localhost:{developmentServerState.Port}/")) };
            using HttpRequestMessage httpRequestMessage = new(httpMethod, path);
            httpRequestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SessionToken(developmentServerState));
            if (json is not null)
            {
                httpRequestMessage.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage);
            string text = await httpResponseMessage.Content.ReadAsStringAsync();
            JsonObject? jsonObject = null;
            try
            {
                jsonObject = JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
            }

            if (!httpResponseMessage.IsSuccessStatusCode || jsonObject is null)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The server answered {(int)httpResponseMessage.StatusCode}. {(jsonObject is null ? null : new NodeErrorResult(jsonObject).Message)}"));
            }

            return jsonObject;
        }
    }
}
