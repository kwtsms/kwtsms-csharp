using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace KwtSMS
{
    /// <summary>
    /// Internal HTTP request handler for kwtSMS API calls.
    /// </summary>
    internal static class HttpRequest
    {
        // A followed redirect would repeat the request; a send must go out once.
        private static HttpClient _client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        internal static HttpClient Client
        {
            get => _client;
            set => _client = value;
        }

        // Replaced by the tests with a local server address.
        internal static string BaseUrl { get; set; } = "https://www.kwtsms.com/API/";

        internal const string UnknownOutcomeAction =
            "The message may have been accepted. Check the Sending Queue or message " +
            "reports in your kwtSMS account before you send it again.";

        // The body is written only once a connection is up, so this tells a lost answer from a request that never left.
        private sealed class SendContent : HttpContent
        {
            private readonly byte[] _body;

            internal SendContent(string json)
            {
                _body = Encoding.UTF8.GetBytes(json);
                Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            }

            internal bool Started { get; private set; }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                // HTTP handlers may resend a request on their own; a send must go out once.
                if (Started) throw new InvalidOperationException("A send request is never written twice.");
                Started = true;
                return stream.WriteAsync(_body, 0, _body.Length);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _body.Length;
                return true;
            }
        }

        // Null when the reply to a send is a clear answer, else the reason it is not.
        private static string? UnclearSendReply(int status, string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return $"HTTP {status}: empty response body";

            var reply = ParseJsonResponse(body);
            reply.TryGetValue("result", out var result);
            reply.TryGetValue("code", out var code);

            // ParseJsonResponse marks unreadable bodies with PARSE_ERROR.
            if (result == null || code?.ToString() == "PARSE_ERROR") return $"HTTP {status}: no readable result in the reply";

            var apiError = result.ToString() == "ERROR" &&
                           (code?.ToString() ?? "").StartsWith("ERR", StringComparison.Ordinal);
            if (status >= 300 && status < 400 && !apiError) return $"HTTP {status}: redirect not followed";
            return status >= 500 && !apiError ? $"HTTP {status}: server error" : null;
        }

        private static Dictionary<string, object?> UnknownOutcome(
            string logFile, Dictionary<string, object?> payload, string description, string logDetail)
        {
            var response = new Dictionary<string, object?>
            {
                ["result"] = "ERROR",
                ["code"] = "UNKNOWN_OUTCOME",
                ["description"] = description,
                ["action"] = UnknownOutcomeAction
            };
            Logger.WriteLog(logFile, "send", payload, response, false, logDetail);
            return response;
        }

        /// <summary>
        /// POST JSON to a kwtSMS API endpoint and parse the JSON response.
        /// Reads HTTP 4xx/5xx response bodies (kwtSMS returns JSON error details in 403s).
        /// </summary>
        internal static Dictionary<string, object?> Post(
            string endpoint,
            Dictionary<string, object?> payload,
            string logFile,
            string userAgent = "")
        {
            Dictionary<string, object?>? response = null;
            string? errorMsg = null;
            SendContent? sendContent = null;
            var status = 0;

            try
            {
                var url = BaseUrl + endpoint + "/";
                var json = JsonSerializer.Serialize(payload);
                HttpContent content;
                if (endpoint == "send")
                    content = sendContent = new SendContent(json);
                else
                    content = new StringContent(json, Encoding.UTF8, "application/json");

                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Content = content;
#if NETSTANDARD2_0
                // .NET Framework can resubmit on a kept-alive connection.
                if (sendContent != null) request.Headers.ConnectionClose = true;
#endif
                request.Headers.Accept.Clear();
                request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
                // "kwtsms-csharp/<version>", prefixed by the app token when given.
                // Without validation: "a:b" style tokens are fine on the wire but rejected by ProductInfoHeaderValue.
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent.Length > 0 ? userAgent : KwtSmsClient.BuildUserAgent());

                var httpResponse = _client.SendAsync(request).GetAwaiter().GetResult();
                status = (int)httpResponse.StatusCode;
                var body = httpResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                if (sendContent != null)
                {
                    var reason = UnclearSendReply(status, body);
                    if (reason != null) return UnknownOutcome(logFile, payload, reason, reason);
                }

                if (string.IsNullOrWhiteSpace(body))
                {
                    response = new Dictionary<string, object?>
                    {
                        ["result"] = "ERROR",
                        ["code"] = "NETWORK_ERROR",
                        ["description"] = $"HTTP {(int)httpResponse.StatusCode}: empty response body"
                    };
                    errorMsg = response["description"]?.ToString();
                    Logger.WriteLog(logFile, endpoint, payload, response, false, errorMsg);
                    return ApiErrors.EnrichError(response);
                }

                response = ParseJsonResponse(body);

                var ok = response.ContainsKey("result") &&
                         response["result"]?.ToString() == "OK";

                if (!ok)
                {
                    response = ApiErrors.EnrichError(response);
                    errorMsg = response.ContainsKey("description")
                        ? response["description"]?.ToString()
                        : "Unknown error";
                }

                Logger.WriteLog(logFile, endpoint, payload, response, ok, errorMsg);
                PreferExactCredits(response); // prefer *-exact credit fields
                return response;
            }
            catch (Exception ex) when (sendContent != null && (sendContent.Started || status > 0))
            {
                var description = ex is TaskCanceledException
                    ? "Request timed out after 15 seconds"
                    : "The connection failed after the request was sent.";
                return UnknownOutcome(logFile, payload, description, $"Unknown outcome: {ex.Message}");
            }
            catch (TaskCanceledException)
            {
                response = new Dictionary<string, object?>
                {
                    ["result"] = "ERROR",
                    ["code"] = "TIMEOUT",
                    ["description"] = "Request timed out after 15 seconds"
                };
                errorMsg = response["description"]?.ToString();
                Logger.WriteLog(logFile, endpoint, payload, response, false, errorMsg);
                return ApiErrors.EnrichError(response);
            }
            catch (HttpRequestException ex)
            {
                // Log the real exception detail; return a generic message to the caller
                // to avoid leaking internal service URLs or infrastructure details.
                errorMsg = $"Network error: {ex.Message}";
                response = new Dictionary<string, object?>
                {
                    ["result"] = "ERROR",
                    ["code"] = "NETWORK_ERROR",
                    ["description"] = "Could not connect to the SMS service. Check your network connection."
                };
                Logger.WriteLog(logFile, endpoint, payload, response, false, errorMsg);
                return ApiErrors.EnrichError(response);
            }
            catch (Exception ex)
            {
                // Log the real exception detail; return a generic message to the caller.
                errorMsg = $"Client error: {ex.Message}";
                response = new Dictionary<string, object?>
                {
                    ["result"] = "ERROR",
                    ["code"] = "CLIENT_ERROR",
                    ["description"] = "An unexpected error occurred in the SMS client."
                };
                Logger.WriteLog(logFile, endpoint, payload, response, false, errorMsg);
                return ApiErrors.EnrichError(response);
            }
        }

        /// <summary>
        /// Sets each plain credit key to its *-exact value when that is numeric; the *-exact keys stay.
        /// prefer *-exact credit fields
        /// </summary>
        internal static void PreferExactCredits(Dictionary<string, object?> dict)
        {
            foreach (var k in new[] { "available", "purchased", "points-charged", "balance-after" })
            {
                if (dict.TryGetValue(k + "-exact", out var exact) && (exact is double || exact is long || exact is int || exact is decimal))
                    dict[k] = exact;
            }
        }

        private static Dictionary<string, object?> ParseJsonResponse(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return JsonElementToDict(doc.RootElement);
            }
            catch
            {
                return new Dictionary<string, object?>
                {
                    ["result"] = "ERROR",
                    ["code"] = "PARSE_ERROR",
                    ["description"] = $"Failed to parse API response: {body}"
                };
            }
        }

        internal static Dictionary<string, object?> JsonElementToDict(JsonElement element)
        {
            var dict = new Dictionary<string, object?>();

            if (element.ValueKind != JsonValueKind.Object)
            {
                dict["_raw"] = element.ToString();
                return dict;
            }

            foreach (var prop in element.EnumerateObject())
            {
                dict[prop.Name] = JsonElementToObject(prop.Value);
            }

            return dict;
        }

        internal static object? JsonElementToObject(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    return element.GetString();
                case JsonValueKind.Number:
                    if (element.TryGetInt64(out var longVal))
                        return longVal;
                    return element.GetDouble();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.Null:
                    return null;
                case JsonValueKind.Array:
                    var list = new List<object?>();
                    foreach (var item in element.EnumerateArray())
                    {
                        list.Add(JsonElementToObject(item));
                    }
                    return list;
                case JsonValueKind.Object:
                    return JsonElementToDict(element);
                default:
                    return element.ToString();
            }
        }
    }
}
