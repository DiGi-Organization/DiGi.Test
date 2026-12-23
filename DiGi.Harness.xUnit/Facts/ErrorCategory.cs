using DiGi.Harness.Classes;
using DiGi.Harness.Enums;
using System.Net;

namespace DiGi.Harness.xUnit
{
    public partial class Facts
    {
        /// <summary>
        /// Tests that <see cref="Modify.CompleteAsync(HttpClient?, ProviderConfiguration?, System.Text.Json.Nodes.JsonObject?, Func{HarnessEvent, CancellationToken, Task}?, System.Diagnostics.Stopwatch?, Action{Usage}?, CancellationToken)"/> tells a refused key, a used-up limit, a request to wait and a refused request apart from other failures, for the statuses and error shapes of the services, errors inside a stream included, and that an error sent as a plain string or wrapped in an array is read instead of throwing.
        /// </summary>
        [Fact]
        public async Task CompleteAsync_ErrorCategory()
        {
            (int StatusCode, string Body, ErrorCategory ErrorCategory, string Message)[] cases =
            [
                (401, """{"error":{"type":"authentication_error","message":"invalid x-api-key"}}""", ErrorCategory.KeyRefused, "invalid x-api-key"),
                (403, """{"error":{"type":"permission_error","message":"No permission"}}""", ErrorCategory.KeyRefused, "No permission"),
                (403, """{"error":{"code":"unsupported_country_region_territory","message":"Country not supported"}}""", ErrorCategory.RequestRefused, "Country not supported"),
                (403, """{"error":{"code":403,"message":"Key limit exceeded"}}""", ErrorCategory.LimitReached, "Key limit exceeded"),
                (400, """[{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT"}}]""", ErrorCategory.KeyRefused, "Please pass a valid API key."),
                (400, """{"error":{"type":"invalid_request_error","message":"You have reached your specified API usage limits."}}""", ErrorCategory.LimitReached, "usage limits"),
                (400, """{"error":{"type":"invalid_request_error","message":"messages: too short"}}""", ErrorCategory.RequestRefused, "messages: too short"),
                (402, """{"error":{"message":"Insufficient Balance"}}""", ErrorCategory.LimitReached, "Insufficient Balance"),
                (429, """{"error":{"code":"insufficient_quota","message":"You exceeded your current quota"}}""", ErrorCategory.LimitReached, "current quota"),
                (429, """{"error":{"code":"rate_limit_exceeded","message":"Rate limit reached"}}""", ErrorCategory.TooManyRequests, "Rate limit reached"),
                (429, """[{"error":{"code":429,"message":"You exceeded your current quota.","status":"RESOURCE_EXHAUSTED","details":[{"violations":[{"quotaId":"GenerateRequestsPerMinutePerProjectPerModel"}]},{"retryDelay":"19.2s"}]}}]""", ErrorCategory.TooManyRequests, "current quota"),
                (429, """[{"error":{"code":429,"message":"You exceeded your current quota.","status":"RESOURCE_EXHAUSTED","details":[{"violations":[{"quotaId":"GenerateRequestsPerDayPerProjectPerModel"}]},{"retryDelay":"19.2s"}]}}]""", ErrorCategory.LimitReached, "current quota"),
                (429, """{"error":{"code":"rate_limit_exceeded","message":"Request too large for the model on tokens per min"}}""", ErrorCategory.RequestRefused, "Request too large"),
                (408, """{"error":{"message":"Timed out"}}""", ErrorCategory.UpstreamFault, "Timed out"),
                (200, "data: {\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"prompt is too long\"}}\n\n", ErrorCategory.RequestRefused, "prompt is too long"),
                (429, """{"error":{"message":"Slow down"}}""", ErrorCategory.TooManyRequests, "Slow down"),
                (200, "data: {\"type\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"message\":\"Wait\"}}\n\n", ErrorCategory.TooManyRequests, "Wait"),
                (500, """{"error":{"message":"rate_limit_error"}}""", ErrorCategory.UpstreamFault, "rate_limit_error"),
                (404, """{"error":"model not loaded"}""", ErrorCategory.RequestRefused, "model not loaded"),
                (404, """{"type":"error","error":{"type":"not_found_error","message":"model: claude-gone"}}""", ErrorCategory.ModelNotFound, "claude-gone"),
                (400, """{"error":{"message":"Model Not Exist"}}""", ErrorCategory.ModelNotFound, "Model Not Exist"),
                (400, "\"text\"", ErrorCategory.RequestRefused, "text"),
                (200, "data: {\"error\":\"model crashed\"}\n\n", ErrorCategory.UpstreamFault, "model crashed"),
                (200, "data: {\"error\":{\"code\":402,\"message\":\"No money\"}}\n\n", ErrorCategory.LimitReached, "No money"),
                (200, "data: {\"error\":{\"code\":\"invalid_api_key\",\"message\":\"Wrong\"}}\n\n", ErrorCategory.KeyRefused, "Wrong"),
            ];

            foreach ((int statusCode, string body, ErrorCategory errorCategory, string message) in cases)
            {
                StubHttpMessageHandler stubHttpMessageHandler = new();
                stubHttpMessageHandler.Enqueue((HttpStatusCode)statusCode, body, statusCode == 200 ? "text/event-stream" : "application/json");
                using HttpClient httpClient = new(stubHttpMessageHandler);

                CompletionResult completionResult = await httpClient.CompleteAsync(ProviderConfiguration_Key(Key_Test), [], null, null);
                Assert.True(errorCategory == completionResult.ErrorCategory, $"{statusCode} {body}: {completionResult.ErrorCategory}");
                Assert.Contains(message, completionResult.ErrorMessage);
                Assert.Null(completionResult.Message);
                Assert.Equal(errorCategory == ErrorCategory.TooManyRequests && body.Contains("retryDelay") ? 20 : null, completionResult.RetryAfterSeconds);
            }
        }

        /// <summary>
        /// Tests <see cref="Query.RetryAfterSeconds(string?)"/>: the delay in the body is read and rounded up; no body, no delay, zero and a value that is not seconds give null.
        /// </summary>
        [Fact]
        public void RetryAfterSeconds()
        {
            Assert.Equal(20, Query.RetryAfterSeconds("{\"retryDelay\": \"19.2s\"}"));
            Assert.Equal(7, Query.RetryAfterSeconds("{\"retryDelay\":\"7s\"}"));

            foreach (string? error in new string?[] { null, string.Empty, "{}", "{\"retryDelay\":\"0s\"}", "{\"retryDelay\":\"soon\"}", "{\"retryDelay\":\"999999999999s\"}" })
            {
                Assert.Null(Query.RetryAfterSeconds(error));
            }
        }

        /// <summary>
        /// Tests <see cref="Query.WithoutKey(string?, string?)"/>: whole, cut, shortened and masked keys and keys of other accounts go, ordinary words, model names and request ids stay, and null and empty texts pass through.
        /// </summary>
        [Fact]
        public void WithoutKey()
        {
            string removed = Constants.ApiKey.Replacement;

            Assert.Null(Query.WithoutKey(null, Key_Test));
            Assert.Equal(string.Empty, Query.WithoutKey(string.Empty, Key_Test));

            Assert.Equal($"Key {removed}.", Query.WithoutKey($"Key {Key_Test}.", Key_Test));
            Assert.Equal($"Key {removed}", Query.WithoutKey("Key 0123456789GhIj", Key_Test));
            Assert.Equal($"Key {removed} is wrong", Query.WithoutKey("Key sk-...WxYz is wrong", Key_Test));
            Assert.Equal($"Key {removed} is wrong", Query.WithoutKey("Key abc1…f9e8 is wrong", "abc1-22-33-f9e8"));
            Assert.Equal($"Your api key: {removed} is invalid", Query.WithoutKey("Your api key: ****WxYz is invalid", Key_Test));
            Assert.Equal($"Other {removed}", Query.WithoutKey("Other AIzaSyA-1234567890", null));
            Assert.Equal($"Short {removed}", Query.WithoutKey("Short a+b/c=", "a+b/c="));

            string text = "Model claude-haiku-4-5-20251001 not found... see request req_011CSHoEeqs5C35K2UUqR7Fy (authentication_error).";
            Assert.Equal(text, Query.WithoutKey(text, Key_Test));
            Assert.Equal(text, Query.WithoutKey(text, null));
        }
    }
}
