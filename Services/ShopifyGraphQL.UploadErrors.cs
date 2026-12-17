using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ShopifyCrm.Services;

public sealed partial class ShopifyGraphQL
{
    // Only published storage error identifiers survive. Never retain messages, policy, URLs or raw bodies.
    private static readonly HashSet<string> UploadErrorCodes = new(StringComparer.Ordinal)
    {
        "AccessDenied", "InvalidAccessKeyId", "SignatureDoesNotMatch", "ExpiredToken", "RequestExpired",
        "InvalidPolicyDocument", "MalformedPOSTRequest", "InvalidArgument", "InvalidRequest", "MissingRequiredField",
        "EntityTooLarge", "EntityTooSmall", "KeyTooLongError", "IncorrectNumberOfFilesInPostRequest",
        "MaxPostPreDataLengthExceededError", "InvalidToken", "NoSuchBucket", "NotImplemented", "InternalError",
        "SlowDown", "RequestTimeTooSkewed", "BadDigest", "InvalidDigest", "InvalidSecurity", "MethodNotAllowed",
        "AuthorizationQueryParametersError", "RequestTimeout", "PreconditionFailed"
    };

    private async Task<(string? Code, string? RequestId)> ReadUploadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        const int limit = 8192;
        string? code = null, requestId = null;
        // Request IDs restricted to established AWS hex/Google hex/Shopify UUID forms, not arbitrary response text.
        foreach (var header in new[] { "x-amz-request-id", "x-request-id" })
            if (response.Headers.TryGetValues(header, out var values))
                requestId = SafeRequestId(values.FirstOrDefault());
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var bytes = new byte[limit + 1];
            var count = 0;
            while (count < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(count), ct);
                if (read == 0) break;
                count += read;
            }
            if (count > limit) return (null, requestId); // Reject truncated documents; bounded even without Content-Length.
            using var input = new MemoryStream(bytes, 0, count, writable: false);
            var type = response.Content.Headers.ContentType?.MediaType;
            if (type is "application/xml" or "text/xml")
            {
                using var reader = XmlReader.Create(input, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit
                });
                var root = XDocument.Load(reader).Root;
                if (root?.Name == "Error")
                {
                    code = root.Element("Code")?.Value;
                    requestId ??= SafeRequestId(root.Element("RequestId")?.Value);
                }
            }
            else if (type == "application/json")
            {
                using var json = JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = 16 });
                var root = json.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                {
                    if (TryString(error, "code", out var value)) code = value;
                    if (TryString(error, "requestId", out var id)) requestId ??= SafeRequestId(id);
                }
            }
        }
        catch (Exception e) when ((e is XmlException or JsonException or IOException or HttpRequestException or InvalidOperationException) && LogFailure(e, "upload-error-diagnostics"))
        { /* Diagnostic parsing/transport cannot replace known HTTP failure. Cancellation still propagates. */ }
        return (code != null && UploadErrorCodes.Contains(code) ? code : null, requestId);
    }

    private static string? SafeRequestId(string? value) => value != null && Regex.IsMatch(value,
        @"\A(?:[A-Fa-f0-9]{16,64}|[A-Fa-f0-9]{8}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{12})\z",
        RegexOptions.CultureInvariant) ? value : null;
}
