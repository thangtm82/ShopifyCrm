using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ShopifyCrm.Services;

public sealed class QuoteSyncOptions
{
    public bool Enabled { get; set; }
    public string Store { get; set; } = "";
    public string BaseUrl { get; set; } = "https://web.signcustomiser.com";
    public string ApiKey { get; set; } = "";
}
public record QuotePage(List<JObject> Data, string? NextCursor);
public class SignCustomiserApi(HttpClient http, QuoteSyncOptions options)
{
    public async Task<QuotePage> GetPageAsync(DateTime? from, DateTime to, string? cursor, CancellationToken ct)
    {
        string Date(DateTime d) => d.ToString("yyyy-MM-dd");
        var url = options.BaseUrl.TrimEnd('/') + "/api/v3/quotes?limit=100&filter%5Bcreated_to%5D=" + Date(to);
        if (from.HasValue) url += "&filter%5Bcreated_from%5D=" + Date(from.Value);
        if (cursor != null) url += "&cursor=" + Uri.EscapeDataString(cursor);
        for (var attempt = 0; ; attempt++)
        {
            TimeSpan delay;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
                using var response = await http.SendAsync(request, ct);
                if (response.IsSuccessStatusCode)
                {
                    var text = await response.Content.ReadAsStringAsync(ct);
                    using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
                    var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    if (root["data"] is not JArray data || root["pagination"] is not JObject pagination ||
                        pagination["has_more"]?.Type != JTokenType.Boolean || data.Any(x => x is not JObject))
                        throw new InvalidDataException("Malformed quote page.");
                    var more = pagination.Value<bool>("has_more");
                    var next = pagination["next_cursor"];
                    if (more && (data.Count == 0 || next?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string?)next)))
                        throw new InvalidDataException("Missing continuation cursor.");
                    return new(data.Cast<JObject>().ToList(), more ? (string?)next : null);
                }
                if (attempt >= 3 || !(response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500))
                    throw new HttpRequestException($"Quote API HTTP {(int)response.StatusCode}.", null, response.StatusCode);
                var retry = response.Headers.RetryAfter;
                delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(1 << attempt);
                // Do not retry before a long server-directed Retry-After. Next scheduled run can retry.
                if (delay > TimeSpan.FromMinutes(1)) throw new HttpRequestException("Quote API Retry-After exceeds retry budget.", null, response.StatusCode);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == null && attempt < 3)
            { delay = TimeSpan.FromSeconds(1 << attempt); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && attempt < 3)
            { delay = TimeSpan.FromSeconds(1 << attempt); }
            await Task.Delay(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, ct);
        }
    }
}

