using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Services;

public sealed class ShopifyOptions
{
    public string Shop { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string ApiVersion { get; set; } = "";
}

public sealed partial class ShopifyGraphQL
{
    public static IReadOnlyDictionary<string, (decimal Price, string Sku)> SizeVariants { get; } =
        new ReadOnlyDictionary<string, (decimal Price, string Sku)>(new Dictionary<string, (decimal Price, string Sku)>(StringComparer.Ordinal)
        {
            ["20in | 50cm"] = (249.00m, "SIZE-20"),
            ["24in | 61cm"] = (319.00m, "SIZE-24"),
            ["30in | 75cm"] = (379.00m, "SIZE-30"),
            ["35in | 88cm"] = (476.00m, "SIZE-35"),
            ["40in | 100cm"] = (580.00m, "SIZE-40"),
            ["47in | 120cm"] = (729.00m, "SIZE-47"),
            ["50in | 127cm"] = (779.00m, "SIZE-50"),
            ["60in | 152cm"] = (1029.00m, "SIZE-60"),
            ["70in | 178cm"] = (1249.00m, "SIZE-70"),
            ["80in | 203cm"] = (1846.00m, "SIZE-80")
        });

    public sealed record Product(string Id, string Title, string Handle, string Status)
    {
        public CollectionTarget[]? Collections { get; init; }
    }
    // Remote error messages/bodies are deliberately excluded: they can echo credentials or product data.
    public sealed record Error(string Code, string Stage, HttpStatusCode? HttpStatus = null,
        string? ProviderCode = null, string? RequestId = null);
    public sealed record Result(Product? Product, IReadOnlyList<Error> Errors)
    {
        public bool IsSuccess => Product is not null && ValidProductId(Product.Id) && Product.Status == "ACTIVE" && Errors.Count == 0;
    }

    private const string Mutation = "mutation CreateProduct($input: ProductSetInput!) { productSet(synchronous: true, input: $input) { product { id title handle status } productSetOperation { id status } userErrors { code field message } } }";
    private readonly HttpClient _http;
    private readonly ILogger<ShopifyGraphQL> _log;
    private readonly Uri _tokenUrl;
    private readonly Uri _graphqlUrl;
    private readonly string _clientId;
    private readonly string _clientSecret;

    // DI supplies configuration and a dedicated client with automatic redirects/retries disabled.
    // Missing settings fail on service resolution, not app startup. Verify schema support for the explicit version.
    public ShopifyGraphQL(HttpClient http, ShopifyOptions options, ILogger<ShopifyGraphQL>? log = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        var (shop, clientId, clientSecret, apiVersion) = (options.Shop, options.ClientId, options.ClientSecret, options.ApiVersion);
        if (shop is null || !Regex.IsMatch(shop, @"\A[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.myshopify\.com\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Expected a canonical myshopify.com hostname.", nameof(shop));
        if (apiVersion is null || !Regex.IsMatch(apiVersion, @"\A[0-9]{4}-(01|04|07|10)\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Expected an explicit quarterly API version (YYYY-MM).", nameof(apiVersion));
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSecret);
        _log = log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ShopifyGraphQL>.Instance;
        _http = http;
        _clientId = clientId;
        _clientSecret = clientSecret;
        _tokenUrl = new Uri($"https://{shop.ToLowerInvariant()}/admin/oauth/access_token");
        _graphqlUrl = new Uri($"https://{shop.ToLowerInvariant()}/admin/api/{apiVersion}/graphql.json");
    }

    // Creation confirms ACTIVE only. Publication is a separate durable processor phase.
    // Validated sales description is body; product media remains separate.
    // ponytail: one token per creation; add expiry-aware caching only when call volume requires it.
    public async Task<Result> CreateProductAsync(string title, string description, string image1, string image2,
        string? image1Alt = null, string? image2Alt = null, CancellationToken cancellationToken = default,
        string? customerEmail = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Legacy URL pair cannot prove two generated slots with visual verification. No network on this path.
        await Task.CompletedTask;
        throw new InvalidDataException("URL-only product creation is disabled; use the two-image job workflow (only slot1 visually verified).");
    }

    private static readonly (string Url, string Alt)[] AdditionalProductImages =
    [
        ("https://customneonstudio.com/cdn/shop/files/Neon_sign_size_guide_infographic_20261026111144.jpg", "Neon sign size guide"),
        ("https://customneonstudio.com/cdn/shop/files/Neon_sign_size_guide_infographic_20261026111336.jpg", "Neon sign color reference")
    ];

    private async Task<Result> SetProductAsync(string token, string title, string description, IReadOnlyList<UploadedImage> images,
        CollectionTarget[] collectionTargets, string customerEmail, string logoName,
        CancellationToken cancellationToken)
    {
        const string stage = "productSet";
        Product? knownProduct = null;
        HttpStatusCode? failedHttpStatus = null;
        Result SetFail(string code, string failedStage, HttpStatusCode? status = null) => Fail(code, failedStage, status) with { Product = knownProduct };
        try
        {

            var input = new
            {
                title, descriptionHtml = description, status = "ACTIVE",
                productType = "Custom LED Neon Sign", templateSuffix = "custom-logo", tags = new[] { "Custom LED Neon Sign" },
                collections = collectionTargets.Where(x => !x.Smart).Select(x => x.Id).ToArray(),
                // Existing PRODUCT definitions verified; email storefront/customer-account access is NONE.
                metafields = new[]
                {
                    new { @namespace = "custom", key = "customer_email", type = "single_line_text_field", value = customerEmail },
                    new { @namespace = "custom", key = "logo_name", type = "single_line_text_field", value = logoName }
                },
                files = images.Select(image => new { contentType = "IMAGE", originalSource = image.ResourceUrl, alt = (string?)image.Alt }).Concat(AdditionalProductImages.Select(image => new { contentType = "IMAGE", originalSource = image.Url, alt = (string?)image.Alt })).ToArray(),
                productOptions = new[] { new { name = "Size", position = 1, values = SizeVariants.Keys.Select(size => new { name = size }).ToArray() } },
                variants = SizeVariants.Select(size => new
                {
                    optionValues = new[] { new { optionName = "Size", name = size.Key } },
                    price = size.Value.Price.ToString("F2", CultureInfo.InvariantCulture),
                    sku = size.Value.Sku,
                    inventoryPolicy = "CONTINUE"
                }).ToArray()
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, _graphqlUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { query = Mutation, variables = new { input } }), Encoding.UTF8, "application/json")
            };
            request.Headers.Add("X-Shopify-Access-Token", token);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) failedHttpStatus = response.StatusCode;
            // Bound both success/error JSON. Error bodies may still identify a created product.
            const int limit = 65536;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var bytes = new byte[limit + 1];
            var count = 0;
            while (count < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(count), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                count += read;
            }
            if (count > limit) return SetFail(failedHttpStatus.HasValue ? "http_error" : "invalid_response", stage, failedHttpStatus);
            using var json = JsonDocument.Parse(bytes.AsMemory(0, count), new JsonDocumentOptions { MaxDepth = 32 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return SetFail(failedHttpStatus.HasValue ? "http_error" : "invalid_response", stage, failedHttpStatus);
            // Partial GraphQL data can identify a created product even when error fields are invalid.
            // Empty optional metadata preserves identity only; full validation below still gates success.
            JsonElement set = default;
            var hasSet = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("productSet", out set) && set.ValueKind == JsonValueKind.Object;
            if (hasSet && set.TryGetProperty("product", out var returned) && TryString(returned, "id", out var returnedId) && ValidProductId(returnedId))
            {
                TryString(returned, "title", out var returnedTitle);
                TryString(returned, "handle", out var returnedHandle);
                TryString(returned, "status", out var returnedStatus);
                knownProduct = new(returnedId, returnedTitle, returnedHandle, returnedStatus) { Collections = collectionTargets };
            }
            if (failedHttpStatus.HasValue) return SetFail("http_error", stage, failedHttpStatus);
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind != JsonValueKind.Null)
            {
                if (errors.ValueKind != JsonValueKind.Array) return SetFail("invalid_response", stage);
                if (errors.GetArrayLength() != 0) return SetFail("graphql_errors", stage);
            }
            if (!hasSet || !set.TryGetProperty("userErrors", out var userErrors) || userErrors.ValueKind != JsonValueKind.Array)
                return SetFail("invalid_response", stage);
            if (userErrors.GetArrayLength() != 0) return SetFail("user_errors", stage);
            if (set.TryGetProperty("productSetOperation", out var operation) && operation.ValueKind != JsonValueKind.Null)
            {
                if (!TryString(operation, "status", out var operationStatus) || operationStatus != "COMPLETE")
                    return SetFail("operation_not_complete", stage);
            }
            if (!set.TryGetProperty("product", out var product) ||
                !TryString(product, "id", out var id) || !ValidProductId(id) ||
                !TryString(product, "title", out var productTitle) || !TryString(product, "handle", out var handle) ||
                !TryString(product, "status", out var status)) return SetFail("missing_or_invalid_product", stage);
            if (status != "ACTIVE") return new Result(new Product(id, productTitle, handle, status) { Collections = collectionTargets }, [new Error("unexpected_product_status", stage)]);
            return new Result(new Product(id, productTitle, handle, status) { Collections = collectionTargets }, Array.Empty<Error>());
        }
        catch (OperationCanceledException e) when (LogFailure(e, stage, knownProduct?.Id)) { return SetFail(failedHttpStatus.HasValue ? "http_error" : "cancelled_or_timeout", stage, failedHttpStatus); }
        catch (HttpRequestException e) when (LogFailure(e, stage, knownProduct?.Id)) { return SetFail(failedHttpStatus.HasValue ? "http_error" : "transport_error", stage, failedHttpStatus); }
        catch (IOException e) when (LogFailure(e, stage, knownProduct?.Id)) { return SetFail(failedHttpStatus.HasValue ? "http_error" : "transport_error", stage, failedHttpStatus); }
        catch (JsonException e) when (LogFailure(e, stage, knownProduct?.Id)) { return SetFail(failedHttpStatus.HasValue ? "http_error" : "invalid_json", stage, failedHttpStatus); }
    }

    // Keep durable result/cancellation semantics; log exceptions before conversion to safe error codes.
    private bool LogFailure(Exception exception, string step, string? productId = null)
    {
        _log.LogError(exception, "Shopify operation failed at step {Step}, product {ProductId} ({ErrorType}).", step, productId ?? "unconfirmed", exception.GetType().Name);
        return true;
    }

    private static Result Fail(string code, string stage, HttpStatusCode? status = null,
        string? providerCode = null, string? requestId = null) =>
        new(null, new[] { new Error(code, stage, status, providerCode, requestId) });

    private static bool TryString(JsonElement element, string name, out string value)
    {
        value = "";
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            return false;
        value = property.GetString()!;
        return !string.IsNullOrWhiteSpace(value);
    }

    private static void ValidateImage(string value, string name)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Expected an absolute HTTPS image URL without credentials, custom port or fragment.", name);
    }
}
