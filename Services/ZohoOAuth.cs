using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ShopifyCrm.Services;

public sealed class ZohoOAuthOptions
{
    public string AccountsBaseUrl { get; set; } = "https://accounts.zoho.com";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string RefreshToken { get; set; } = "";

    public void Validate()
    {
        if (!Uri.TryCreate(AccountsBaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("ZohoOAuth:AccountsBaseUrl must be an HTTPS URL.");
        if (string.IsNullOrWhiteSpace(ClientId) || string.IsNullOrWhiteSpace(ClientSecret) || string.IsNullOrWhiteSpace(RefreshToken))
            throw new InvalidOperationException("ZohoOAuth credentials are required.");
    }
}

public sealed record ZohoAccessToken(string Value, TimeSpan ExpiresIn);

public sealed class ZohoAccessTokenProvider(ZohoOAuthClient oauth, ZohoMailOptions? mailOptions = null)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? value;
    private DateTimeOffset expiresAt;

    public async Task<string> GetAsync(CancellationToken ct = default)
    {
        // Static token remains authoritative; OAuth refresh is fallback only.
        if (!string.IsNullOrWhiteSpace(mailOptions?.AccessToken)) return mailOptions.AccessToken;
        if (value is not null && expiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return value;
        await gate.WaitAsync(ct);
        try
        {
            if (value is not null && expiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return value;
            var token = await oauth.RefreshAccessTokenAsync(ct);
            if (token is null || string.IsNullOrWhiteSpace(token.Value)) throw new InvalidOperationException("Zoho OAuth token unavailable.");
            value = token.Value;
            expiresAt = DateTimeOffset.UtcNow.Add(token.ExpiresIn);
            return value;
        }
        finally { gate.Release(); }
    }
}

public sealed class ZohoOAuthClient(HttpClient http, ZohoOAuthOptions options, ILogger<ZohoOAuthClient> log)
{
    public async Task<ZohoAccessToken?> RefreshAccessTokenAsync(CancellationToken ct = default)
    {
        try
        {
            options.Validate();
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = options.ClientId,
                ["client_secret"] = options.ClientSecret,
                ["refresh_token"] = options.RefreshToken,
                ["grant_type"] = "refresh_token"
            });
            using var response = await http.PostAsync(new Uri(new Uri(options.AccountsBaseUrl.TrimEnd('/') + "/"), "oauth/v2/token"), content, ct);
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("Zoho OAuth refresh failed with HTTP status {Status}.", (int)response.StatusCode);
                return null;
            }

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (!json.RootElement.TryGetProperty("access_token", out var token) || token.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(token.GetString()) ||
                !json.RootElement.TryGetProperty("expires_in", out var expires) || !expires.TryGetInt64(out var seconds) || seconds <= 0)
                return null;
            return new ZohoAccessToken(token.GetString()!, TimeSpan.FromSeconds(seconds));
        }
        catch (HttpRequestException ex) { log.LogError(ex, "Zoho OAuth refresh failed ({ErrorType}).", ex.GetType().Name); return null; }
        catch (JsonException ex) { log.LogError(ex, "Zoho OAuth response invalid ({ErrorType}).", ex.GetType().Name); return null; }
        catch (InvalidOperationException ex) { log.LogError(ex, "Zoho OAuth configuration invalid ({ErrorType}).", ex.GetType().Name); return null; }
    }
}
