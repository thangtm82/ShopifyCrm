using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed class ZohoMailOptions
{
    public string BaseUrl { get; set; } = "https://mail.zoho.com";
    public string AccountId { get; set; } = "";
    public string FolderId { get; set; } = "";
    public string SenderAddress { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string SubjectTemplate { get; set; } = "Your {product_name} neon sign is ready to see";
    public string BodyTemplate { get; set; } = "";
    public string TemplatePath { get; set; } = "Templates/EMAIL_TEMPLATE.md";
    public string StoreBaseUrl { get; set; } = "";

    public void Validate()
    {
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("ZohoMail:BaseUrl must be an HTTPS URL.");
        if (string.IsNullOrWhiteSpace(AccountId) || AccountId.Any(char.IsWhiteSpace)) throw new InvalidOperationException("ZohoMail:AccountId is required.");
        if (!long.TryParse(FolderId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var folderId) || folderId <= 0)
            throw new InvalidOperationException("ZohoMail:FolderId must be a positive numeric ID.");
        ProductMetafields.ValidateEmail(SenderAddress);
        if (AccessToken.Any(char.IsWhiteSpace)) throw new InvalidOperationException("ZohoMail:AccessToken must not contain whitespace.");
        if (string.IsNullOrWhiteSpace(SubjectTemplate)) throw new InvalidOperationException("ZohoMail:SubjectTemplate is required.");
        if (!Uri.TryCreate(StoreBaseUrl, UriKind.Absolute, out _) || StoreBaseUrl.Any(char.IsWhiteSpace)) throw new InvalidOperationException("ZohoMail:StoreBaseUrl is required.");
        _ = baseUri;
    }
}

public sealed class ZohoMailDelivery
{
    public string State { get; set; } = "Pending";
    public string? FailureCode { get; set; }
    public string? ProductUrl { get; set; }
    public string? ProductTitle { get; set; }
    public DateTime? AttemptedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string? MessageId { get; set; }
}

public sealed record ZohoMailMessage(string To, string Subject, string Content);
public sealed record ZohoMailResult(bool Success, string? FailureCode = null, string? MessageId = null);
public sealed record ZohoMailContentResult(bool Success, string? Content = null, string? FailureCode = null);

public sealed class ZohoMailSender(HttpClient http, ZohoMailOptions options, ZohoAccessTokenProvider tokens, ILogger<ZohoMailSender> log)
{
    private Task<string> GetAccessTokenAsync(CancellationToken ct) => tokens.GetAsync(ct);

    public Task<ZohoMailResult> SendTestAsync(string recipient, string productTitle, string productUrl, string imageUrl, string subjectTemplate, string bodyTemplate, CancellationToken ct)
    {
        var quote = new QuoteRecord();
        var document = new MockupDocument { Product = new ProductCreation { Images = [new ShopifyGraphQL.UploadedImage("test", imageUrl)] } };
        return SendAsync(recipient, productTitle, productUrl, quote, document, ct, subjectTemplate, bodyTemplate);
    }

    public Task<ZohoMailResult> SendAsync(string recipient, string productTitle, string productUrl, QuoteRecord quote, MockupDocument document, CancellationToken ct)
        => SendAsync(recipient, productTitle, productUrl, quote, document, ct, options.SubjectTemplate, options.BodyTemplate);

    private async Task<ZohoMailResult> SendAsync(string recipient, string productTitle, string productUrl, QuoteRecord quote, MockupDocument document, CancellationToken ct, string subjectTemplate, string bodyTemplate)
    {
        try
        {
            options.Validate();
            var accessToken = await GetAccessTokenAsync(ct);
            ProductMetafields.ValidateEmail(recipient);
            if (string.IsNullOrWhiteSpace(productTitle) || !Uri.TryCreate(productUrl, UriKind.Absolute, out _)) return Failure(log, quote, "invalid_product_data");
            var body = bodyTemplate;
            if (string.IsNullOrWhiteSpace(body))
            {
                var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, options.TemplatePath));
                var templates = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Templates"));
                if (!root.StartsWith(templates + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("ZohoMail template path is outside Templates.");
                body = await File.ReadAllTextAsync(root, ct);
            }
            var rendered = Render(body, productTitle, productUrl, quote, document);
            if (Regex.IsMatch(rendered, @"\{[A-Za-z][A-Za-z0-9_]*\}")) return Failure(log, quote, "unresolved_template_placeholder");
            string subject;
            try { subject = RenderSubject(subjectTemplate, productTitle); }
            catch (InvalidDataException) { return Failure(log, quote, "invalid_subject"); }
            var message = new ZohoMailMessage(recipient, subject, rendered + $"<p><strong>{System.Net.WebUtility.HtmlEncode(productTitle)}</strong><br><a href=\"{System.Net.WebUtility.HtmlEncode(productUrl)}\">Review your product</a></p>");
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(options.BaseUrl.TrimEnd('/') + "/"), $"api/accounts/{Uri.EscapeDataString(options.AccountId)}/messages"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", accessToken);
            request.Content = new StringContent(JsonSerializer.Serialize(new { fromAddress = options.SenderAddress, toAddress = message.To, subject = message.Subject, content = message.Content, mailFormat = "html" }), Encoding.UTF8, "application/json");
            try
            {
                using var response = await http.SendAsync(request, ct);
                //var ctent = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode) { log.LogWarning("Zoho email failed with HTTP status {Status}.", (int)response.StatusCode); return Failure(log, quote, "provider_http_failure"); }
                using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
                if (json.RootElement.ValueKind != JsonValueKind.Object) return Failure(log, quote, "invalid_provider_response");
                if (json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("messageId", out var messageId) && messageId.ValueKind == JsonValueKind.String)
                {
                    var id = messageId.GetString();
                    if (string.IsNullOrWhiteSpace(id)) return Failure(log, quote, "invalid_provider_response");
                    ProductionFlowTelemetry.Write(log, "outbound-email", "succeeded", "quote-" + quote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "provider_confirmed", state: "Sent", providerMessageIdPresent: true);
                    return new(true, MessageId: id);
                }
                if (json.RootElement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object && status.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.GetInt32() == 200) return Failure(log, quote, "provider_message_id_missing");
                return Failure(log, quote, "invalid_provider_response");
            }
            catch (HttpRequestException ex) { log.LogError(ex, "Zoho email transport failed."); return Uncertain(log, quote, "transport_failure"); }
            catch (JsonException ex) { log.LogError(ex, "Zoho email response parse failed."); return Uncertain(log, quote, "invalid_provider_response"); }
        }
        catch (InvalidDataException ex) { log.LogError(ex, "Zoho email input failed."); return Failure(log, quote, "invalid_input"); }
        catch (InvalidOperationException ex) { log.LogError(ex, "Zoho email configuration failed."); return Failure(log, quote, "invalid_configuration"); }
        catch (IOException ex) { log.LogError(ex, "Zoho email template failed."); return Failure(log, quote, "template_failure"); }
    }

    private static ZohoMailResult Failure(ILogger log, QuoteRecord quote, string category) { ProductionFlowTelemetry.Write(log, "outbound-email", "failed", "quote-" + quote.Id, category, state: "Failed"); return new(false, category); }
    private static ZohoMailResult Uncertain(ILogger log, QuoteRecord quote, string category) { ProductionFlowTelemetry.Write(log, "outbound-email", "uncertain", "quote-" + quote.Id, category, state: "Uncertain"); return new(false, category); }

    public string ProductUrl(string handle) => options.StoreBaseUrl.TrimEnd('/') + "/products/" + Uri.EscapeDataString(handle);
    public static string RenderSubject(string template, string productTitle)
    {
        if (string.IsNullOrWhiteSpace(productTitle) || productTitle.Contains('\r') || productTitle.Contains('\n')) throw new InvalidDataException("invalid_subject");
        var subject = template.Replace("{product_name}", productTitle, StringComparison.Ordinal);
        if (subject.Contains('\r') || subject.Contains('\n')) throw new InvalidDataException("invalid_subject");
        if (Regex.IsMatch(subject, @"\{[A-Za-z][A-Za-z0-9_]*\}")) throw new InvalidDataException("unresolved_subject_placeholder");
        return subject;
    }
    public static string Render(string template, string title, string url, QuoteRecord quote, MockupDocument document)
    {
        var name = System.Net.WebUtility.HtmlEncode(QuoteListDisplay.FullName(quote));
        var reference = quote.SubmissionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var size = document.Plan?.Size.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var from = QuoteListDisplay.Field(quote, "From Price", "Min Price", "Budget From");
        var to = QuoteListDisplay.Field(quote, "To Price", "Max Price", "Budget To");
        var image = document.Product?.Images.FirstOrDefault()?.ResourceUrl
            ?? quote.Files.OrderBy(x => x.Position).Select(QuoteListDisplay.ImageUrl).FirstOrDefault(x => x != null)
            ?? "";
        return template.Replace("{ProductTitle}", System.Net.WebUtility.HtmlEncode(title), StringComparison.Ordinal)
            .Replace("{ProductUrl}", System.Net.WebUtility.HtmlEncode(url), StringComparison.Ordinal)
            .Replace("{product_url}", System.Net.WebUtility.HtmlEncode(url), StringComparison.Ordinal)
            .Replace("{product_image1}", System.Net.WebUtility.HtmlEncode(image), StringComparison.Ordinal)
            .Replace("{customer_name}", name, StringComparison.Ordinal).Replace("{ref_num}", reference, StringComparison.Ordinal)
            .Replace("{size}", System.Net.WebUtility.HtmlEncode(size), StringComparison.Ordinal)
            .Replace("{from_price}", System.Net.WebUtility.HtmlEncode(from), StringComparison.Ordinal)
            .Replace("{to_price}", System.Net.WebUtility.HtmlEncode(to), StringComparison.Ordinal)
            .Replace("{image1}", System.Net.WebUtility.HtmlEncode(image), StringComparison.Ordinal);
    }
}
