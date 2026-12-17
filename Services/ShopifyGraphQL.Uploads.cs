using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Services;

public sealed partial class ShopifyGraphQL
{
    public sealed record Image(byte[] Png, string Alt);
    public sealed record UploadedImage(string ResourceUrl, string Alt);
    public sealed record UploadResult(Result Result, IReadOnlyList<UploadedImage> Images)
    {
        // Only PNG pipeline knows its mutable stage; URL creation has historically ambiguous token errors.
        public bool ProvenPreCreateFailure { get; init; }
    }
    private sealed class ShopifyFailure(string code, string stage, HttpStatusCode? status = null,
        string? providerCode = null, string? requestId = null)
        : Exception($"Shopify failure: code={code}; stage={stage}; status={(status.HasValue ? ((int)status.Value).ToString(CultureInfo.InvariantCulture) : "none")}; providerCode={providerCode ?? "none"}; requestId={requestId ?? "none"}")
    {
        public string Code { get; } = code;
        public string Stage { get; } = stage;
        public HttpStatusCode? Status { get; } = status;
        public string? ProviderCode { get; } = providerCode;
        public string? RequestId { get; } = requestId;
    }
    private const string StageMutation = "mutation Stage($input: [StagedUploadInput!]!) { stagedUploadsCreate(input: $input) { stagedTargets { url resourceUrl parameters { name value } } userErrors { field message } } }";
    public static bool ValidProductId(string? id) => id != null && Regex.IsMatch(id, @"\Agid://shopify/Product/[1-9][0-9]*\z", RegexOptions.CultureInvariant);

    public async Task<UploadResult> CreateFromPngAsync(string title, string description, Image image1, Image image2,
        CancellationToken ct = default, string? customerEmail = null, Func<JobTimeline.Signal, Task>? progress = null)
        => await CreateFromPngAsync(title, description, new[] { image1, image2 }, ct, customerEmail, progress);

    public async Task<UploadResult> CreateFromPngAsync(string title, string description, IReadOnlyList<Image> logicalImages,
        CancellationToken ct = default, string? customerEmail = null, Func<JobTimeline.Signal, Task>? progress = null,
        string? notes = null, string? copyContract = null, string? logoType = null)
    {
        _ = ProductPricingPolicy.GetVariants(logoType);
        if (logicalImages == null || logicalImages.Count != MockupPolicy.ImageCount) throw new ArgumentException("Expected two images.");
        ProductMetafields.ValidateEmail(customerEmail);
        var logoName = ProductMetafields.LogoName(title);
        // Fail closed before token/upload: historical callers cannot publish arbitrary HTML or unvalidated legacy copy.
        if (notes == null || copyContract != SalesCopy.Version) throw new InvalidDataException("Validated sales description contract required.");
        MockupPolicy.ValidatePublicDescription(title, description, notes);
        // Reorder once at upload boundary: room first, measurement second. Logical/generation slot identities remain unchanged.
        var slots = new[] { 2, 1 }.Concat(Enumerable.Range(3, logicalImages.Count - 2)).ToArray();
        var images = slots.Select(slot => logicalImages[slot - 1]).ToArray();
        foreach (var image in images)
            if (image == null || string.IsNullOrWhiteSpace(image.Alt) || !MockupPolicy.ValidArtifact(image.Png))
                throw new ArgumentException("Expected valid PNG and paired alt text.");
        foreach (var image in images) MockupPolicy.ValidateAlt(image.Alt);
        var uploaded = new List<UploadedImage>();
        var stage = "token";
        UploadResult Failed(Result result) => new(result, uploaded) { ProvenPreCreateFailure = stage != "productSet" };
        try
        {
            await JobTimeline.ReportAsync(progress, "token", "started");
            var token = await GetTokenAsync(ct);
            await JobTimeline.ReportAsync(progress, "token", "succeeded");
            stage = "collections";
            await JobTimeline.ReportAsync(progress, stage, "started");
            var collections = await ResolveCollectionsAsync(token, ct);
            await JobTimeline.ReportAsync(progress, stage, "succeeded");
            stage = "stagedUploadsCreate";
            await JobTimeline.ReportAsync(progress, stage, "started");
            var names = images.Select(_ => Guid.NewGuid().ToString("N") + ".png").ToArray();
            using var request = new HttpRequestMessage(HttpMethod.Post, _graphqlUrl)
            {
                Content = JsonContent.Create(new { query = StageMutation, variables = new { input = images.Select((image, i) => new
                {
                    filename = names[i], mimeType = "image/png", resource = "PRODUCT_IMAGE", httpMethod = "PUT"
                }).ToArray() } })
            };
            request.Headers.Add("X-Shopify-Access-Token", token);
            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) throw new ShopifyFailure("http_error", stage, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = json.RootElement;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind != JsonValueKind.Null &&
                (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() != 0)) throw new ShopifyFailure("graphql_errors", stage);
            var payload = root.GetProperty("data").GetProperty("stagedUploadsCreate");
            if (payload.GetProperty("userErrors").GetArrayLength() != 0) throw new ShopifyFailure("user_errors", stage);
            var targets = payload.GetProperty("stagedTargets");
            if (targets.GetArrayLength() != images.Length) throw new ShopifyFailure("invalid_targets", stage);
            // Validate ALL targets before uploading anything; configured shop or existing storage host policy.
            for (var i = 0; i < targets.GetArrayLength(); i++)
            {
                var target = targets[i];
                ValidateStagingTarget(target.GetProperty("url").GetString()!, resource: false);
                ValidateStagingTarget(target.GetProperty("resourceUrl").GetString()!, resource: true);
                ValidatePutParameters(target.GetProperty("parameters"), images[i].Png.LongLength);
            }
            await JobTimeline.ReportAsync(progress, stage, "succeeded");
            stage = "upload";
            for (var i = 0; i < images.Length; i++)
            {
                await JobTimeline.ReportAsync(progress, stage, "started", slots[i]);
                var target = targets[i];
                using var bytes = new ByteArrayContent(images[i].Png);
                bytes.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                bytes.Headers.ContentLength = images[i].Png.LongLength;
                using var upload = new HttpRequestMessage(HttpMethod.Put, target.GetProperty("url").GetString()) { Content = bytes };
                foreach (var parameter in target.GetProperty("parameters").EnumerateArray())
                {
                    var name = parameter.GetProperty("name").GetString()!;
                    var value = parameter.GetProperty("value").GetString()!;
                    // Content headers belong to HttpContent; preserve documented content_type spelling as a request header.
                    if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        bytes.Headers.Remove(name);
                        bytes.Headers.Add(name, value);
                    }
                    else if (!name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        upload.Headers.Add(name, value);
                }
                // Dedicated client has no default auth headers; token only attached to GraphQL requests.
                using var result = await _http.SendAsync(upload, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!result.IsSuccessStatusCode)
                {
                    var diagnostic = await ReadUploadErrorAsync(result, ct);
                    throw new ShopifyFailure("http_error", stage, result.StatusCode, diagnostic.Code, diagnostic.RequestId);
                }
                uploaded.Add(new UploadedImage(target.GetProperty("resourceUrl").GetString()!, images[i].Alt));
                await JobTimeline.ReportAsync(progress, stage, "succeeded", slots[i]);
            }
            stage = "productSet";
            await JobTimeline.ReportAsync(progress, stage, "started");
            var created = await SetProductAsync(token, title, description,
                uploaded, collections, customerEmail!, logoName, ct, logoType);
            return new(created, uploaded);
        }
        catch (ShopifyFailure e) when (LogFailure(e, e.Stage)) { return Failed(Fail(e.Code, e.Stage, e.Status, e.ProviderCode, e.RequestId)); }
        catch (OperationCanceledException e) when (LogFailure(e, stage)) { return Failed(Fail("cancelled_or_timeout", stage)); }
        catch (HttpRequestException e) when (LogFailure(e, stage)) { return Failed(Fail("transport_error", stage)); }
        catch (Exception e) when ((e is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException) && LogFailure(e, stage))
        { return Failed(Fail("invalid_response", stage)); }
    }

    private static void ValidatePutParameters(JsonElement parameters, long length)
    {
        if (parameters.ValueKind != JsonValueKind.Array || parameters.GetArrayLength() > 4)
            throw new ArgumentException("Unsupported PUT parameters.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in parameters.EnumerateArray())
        {
            if (!TryString(parameter, "name", out var name) || !TryString(parameter, "value", out var value) ||
                name.Any(char.IsControl) || value.Any(char.IsControl) || !names.Add(name))
                throw new ArgumentException("Invalid PUT header.");
            // Shopify image guide documents content_type and acl. Also accept standard content headers,
            // but never arbitrary auth/routing headers or POST form fields. Validate both targets before sending.
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) || name.Equals("content_type", StringComparison.OrdinalIgnoreCase))
            {
                if (value != "image/png") throw new ArgumentException("PUT MIME mismatch.");
            }
            else if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (value != length.ToString(CultureInfo.InvariantCulture)) throw new ArgumentException("PUT length mismatch.");
            }
            else if (!name.Equals("acl", StringComparison.OrdinalIgnoreCase) || value != "private")
                throw new ArgumentException("Unsupported PUT header.");
        }
    }

    private async Task<string> GetTokenAsync(CancellationToken ct)
    {
        // Prevent header leakage even if a caller supplies an incorrectly configured client.
        if (_http.DefaultRequestHeaders.Any()) throw new ShopifyFailure("unsafe_default_headers", "token");
        using var request = new HttpRequestMessage(HttpMethod.Post, _tokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            { ["grant_type"] = "client_credentials", ["client_id"] = _clientId, ["client_secret"] = _clientSecret })
        };
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new ShopifyFailure("http_error", "token", response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!TryString(json.RootElement, "access_token", out var token) || token.Any(char.IsControl))
            throw new ShopifyFailure("missing_or_invalid_token", "token");
        return token;
    }

    private void ValidateStagingTarget(string value, bool resource)
    {
        ValidateImage(value, nameof(value));
        if (value.Any(char.IsControl) || value.Contains('\\')) throw new ArgumentException("Invalid staging URL spelling.");
        var uri = new Uri(value);
        if (!uri.Host.Equals(_tokenUrl.Host, StringComparison.OrdinalIgnoreCase))
        {
            ValidateStagingUrl(value); // Preserve storage restrictions; never trust arbitrary myshopify.com hosts.
            return;
        }
        // Check original spelling: Uri normalizes dot segments, backslashes and escaped dots.
        // Image docs show no query. Reject query routing, escapes and ambiguous path normalization.
        var authorityAndPath = value[(value.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var slash = authorityAndPath.IndexOf('/');
        var rawPath = slash < 0 ? "" : authorityAndPath[slash..];
        if (!Regex.IsMatch(rawPath, resource
                ? @"\A/admin/tmp/files(?:/[A-Za-z0-9_-][A-Za-z0-9._-]*)*\z"
                : @"\A/admin/tmp/files\z", RegexOptions.CultureInvariant) ||
            rawPath.Split('/').Any(segment => segment is "." or ".."))
            throw new ArgumentException("Unsupported canonical shop staging path.");
    }

    public static void ValidateStagingUrl(string value)
    {
        ValidateImage(value, nameof(value));
        if (value.Any(char.IsControl) || value.Contains('\\')) throw new ArgumentException("Invalid staging URL spelling.");
        var uri = new Uri(value);
        // Provider-domain restriction only; suffix membership does not prove Shopify controls a bucket.
        if (uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback ||
            !(uri.Host.Equals("storage.googleapis.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".storage.googleapis.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Unsupported staging storage host.");
    }
}
