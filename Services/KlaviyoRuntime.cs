using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ShopifyCrm.Services;

public sealed record KlaviyoProfile(string Id);

public sealed class KlaviyoRuntime(HttpClient http, KlaviyoOptions options)
{
    private const string Revision = "2026-10-15";

    public async Task<KlaviyoProfile> GetProfileAsync(string email, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
            throw new ArgumentException("Valid email required.", nameof(email));

        var filter = Uri.EscapeDataString($"equals(email,\"{email}\")");
        using var response = await SendAsync($"/profiles?filter={filter}", ct);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            throw new InvalidDataException("Klaviyo profile not found.");
        var first = data[0];
        if (!first.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString()))
            throw new InvalidDataException("Klaviyo profile ID missing.");
        return new(id.GetString()!);
    }

    public async Task<JsonElement> GetEventsAsync(string email, CancellationToken ct = default)
    {
        var profile = await GetProfileAsync(email, ct);
        var filter = Uri.EscapeDataString($"equals(profile_id,\"{profile.Id}\")");
        using var response = await SendAsync($"/events?filter={filter}&include=metric&sort=-datetime&page[size]=100", ct);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return document.RootElement.Clone();
    }

    private async Task<HttpResponseMessage> SendAsync(string path, CancellationToken ct)
    {
        var url = options.BaseUrl.TrimEnd('/') + path;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Klaviyo-API-Key", options.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.api+json"));
        request.Headers.TryAddWithoutValidation("revision", Revision);
        var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            throw new HttpRequestException($"Klaviyo API HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        }
        return response;
    }
}
