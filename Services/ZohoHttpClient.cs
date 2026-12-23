using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Services;

public sealed class ZohoHttpClient(HttpClient http, ZohoMailOptions options, ZohoAccessTokenProvider tokens, ILogger<ZohoHttpClient> log) : IZohoReadClient, IZohoReadStatusClient
{
    public async Task<IReadOnlyList<ZohoInboundEnvelope>> ReadAsync(ZohoPollingOptions settings, CancellationToken ct)
        => (await ReadWithStatusAsync(settings, ct)).Rows;

    public async Task<ZohoReadResult> ReadWithStatusAsync(ZohoPollingOptions settings, CancellationToken ct)
    {
        try
        {
            options.Validate();
            settings.Validate();
            var result = new List<ZohoInboundEnvelope>();
            for (var page = 0; page < settings.MaxPages; page++)
            {
                var start = page * settings.PageSize + 1;
                var search = string.IsNullOrWhiteSpace(settings.Search) ? "" : $"searchKey={Uri.EscapeDataString(settings.Search)}";
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.BaseUrl.TrimEnd('/')}/api/accounts/{Uri.EscapeDataString(options.AccountId)}/messages/search?{search}&limit={settings.PageSize}&start={start}");
                request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", await tokens.GetAsync(ct));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                {
                    log.LogWarning("Zoho READ failed with HTTP status {Status}.", (int)response.StatusCode); return new(result, "provider_http_failure");
                }
                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (doc.RootElement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object &&
                    status.TryGetProperty("code", out var code) && code.ToString() != "200") return new(result, "provider_http_failure");
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return new(result, "invalid_metadata");
                var count = 0;
                foreach (var x in data.EnumerateArray())
                {
                    count++;
                    if (x.ValueKind != JsonValueKind.Object || Identifier(x, "messageId") is not { } id) continue;
                    DateTime? receivedAt = long.TryParse(Identifier(x, "receivedTime") ?? Identifier(x, "receivedtime"), out var ms) && ms > 0 && ms <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                        ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : null;
                    result.Add(new ZohoInboundEnvelope(id, GetNullable(x, "inReplyTo"), GetNullable(x, "references"),
                        Identifier(x, "conversationId") ?? Identifier(x, "threadId"), ParseInboundBody(x, settings.MaxBodyBytes), [],
                        Subject: System.Net.WebUtility.HtmlDecode(GetNullable(x, "subject")),
                        Sender: GetNullable(x, "fromAddress") ?? GetNullable(x, "sender"),
                        Status2: GetNullable(x, "status2"), ProviderReceivedAt: receivedAt, FolderId: Identifier(x, "folderId")));
                }
                if (count < settings.PageSize) break;
            }
            return new(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            log.LogWarning("Zoho READ unavailable: {ErrorType}.", ex.GetType().Name);
            return new([], "provider_unavailable");
        }
    }

    public Task<ZohoMailContentResult> GetContentAsync(string folderId, string messageId, CancellationToken ct) => ReadContentAsync(folderId, messageId, false, ct);

    public Task<ZohoMailContentResult> GetVerifiedReplyContentAsync(string folderId, string messageId, CancellationToken ct) => ReadContentAsync(folderId, messageId, true, ct);

    private async Task<ZohoMailContentResult> ReadContentAsync(string folderId, string messageId, bool exactReply, CancellationToken ct)
    {
        try
        {
            options.Validate();
            if (string.IsNullOrWhiteSpace(messageId)) return new(false, FailureCode: "invalid_message_id");
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.BaseUrl.TrimEnd('/')}/api/accounts/{Uri.EscapeDataString(options.AccountId)}/folders/{Uri.EscapeDataString(folderId)}/messages/{Uri.EscapeDataString(messageId)}/content" + (exactReply ? "?includeBlockContent=true" : ""));
            request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", await tokens.GetAsync(ct));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) { log.LogWarning("Zoho content lookup failed with HTTP status {Status}.", (int)response.StatusCode); return new(false, FailureCode: "provider_http_failure"); }
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                doc.RootElement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object &&
                    status.TryGetProperty("code", out var code) && code.ToString() != "200" ||
                !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                exactReply && (!SuccessEnvelope(doc.RootElement) || Identifier(data, "messageId") != messageId || !OptionalIdentity(data, "folderId", folderId) || !OptionalIdentity(data, "accountId", options.AccountId)) ||
                !data.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
                return new(false, null, "invalid_content");
            return new(true, content.GetString() ?? "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            log.LogWarning("Zoho content lookup unavailable: {ErrorType}.", ex.GetType().Name);
            return new(false, FailureCode: "provider_unavailable");
        }
    }

    public async Task<ZohoReplyImagesResult> GetVerifiedReplyImagesAsync(string accountId, string folderId, string messageId, string body, CancellationToken ct)
    {
        if (!ValidId(accountId) || !ValidId(folderId) || !ValidId(messageId)) return new([], "invalid_id");
        var latest = ReplyContentExtractor.ExtractLatestReply(body);
        if (!latest.IsVerified) return new([], "reply_body_not_verified");
        var root = $"{options.BaseUrl.TrimEnd('/')}/api/accounts/{accountId}/folders/{folderId}/messages/{messageId}";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, root + "/attachmentinfo?includeInline=true");
            request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", await tokens.GetAsync(ct));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return new([], "provider_http_failure");
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var envelope = doc.RootElement;
            if (!SuccessEnvelope(envelope) || !envelope.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                Identifier(data, "messageId") != messageId || !OptionalIdentity(data, "folderId", folderId) || !OptionalIdentity(data, "accountId", accountId) ||
                !TryInventory(data, "attachments", "hasAttachment", out var attachments, out var attachmentsKnown) ||
                !TryInventory(data, "inline", "hasInline", out var inline, out var inlineKnown))
                return new([], "invalid_metadata");

            // Empty inventory needs affirmative proof. The documented details response gives flags
            // and binds them to the exact message and folder; a missing list alone does not.
            var hasCandidates = attachments.Count > 0 || inline.Count > 0;
            if (hasCandidates ? !attachmentsKnown || !inlineKnown : !await VerifyEmptyInventoryAsync(root, messageId, folderId, accountId, ct))
                return new([], "incomplete_inventory");

            var cids = inline.Select(item => ReplyContentExtractor.NormalizeContentId(item.Cid!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (latest.InlineContentIds.Any(cid => !cids.Contains(cid))) return new([], "incomplete_inventory");

            var replyItems = ExtractReplyImages(attachments, inline, latest);
            var images = new List<ZohoReplyImagePayload>();
            foreach (var item in replyItems)
            {
                if (!ValidImage(item.Name, item.Type)) continue;
                var path = item.Cid is { } cid
                    ? "/inline?contentId=" + Uri.EscapeDataString(cid) + "&fileName=" + Uri.EscapeDataString(item.Name)
                    : "/attachments/" + item.Id;
                var image = await FetchImage(item.Cid is null ? "attachment" : "inline", item.Cid is null ? item.Id : null,
                    item.Cid, item.Name, root + path, ct, item.Type, item);
                if (image.FailureCode is not null) return new([], image.FailureCode);
                images.Add(image);
            }
            // Unsupported files still count as possible replacement artwork. Never fall back to old art.
            return new(images, HasArtworkCandidates: replyItems.Length > 0 || latest.HasUnresolvedImages);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or InvalidOperationException or IOException or OperationCanceledException)
        { return new([], "provider_unavailable"); }
    }

    private sealed record AttachmentInfo(string Id, string? Cid, string Name, string Type, long? Size);

    private static AttachmentInfo[] ExtractReplyImages(IEnumerable<AttachmentInfo> attachments, IEnumerable<AttachmentInfo> inline, LatestReply latest)
        // Ordinary attachments and unclassified inline inventory must remain candidates.
        // Ignore a CID only when it appears exclusively in the recognized quoted content.
        => attachments.Concat(inline.Where(item => !latest.IsQuotedOnly(item.Cid!))).ToArray();

    private async Task<bool> VerifyEmptyInventoryAsync(string root, string messageId, string folderId, string accountId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, root + "/details");
        request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", await tokens.GetAsync(ct));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return false;
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var rootElement = doc.RootElement;
        return SuccessEnvelope(rootElement) && rootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
            Identifier(data, "messageId") == messageId && Identifier(data, "folderId") == folderId && OptionalIdentity(data, "accountId", accountId) &&
            InventoryFlag(data, "hasAttachment") is "0" or "false" && InventoryFlag(data, "hasInline") is "0" or "false";
    }

    private static string? InventoryFlag(JsonElement data, string name) => data.TryGetProperty(name, out var value) ? value.ToString().ToLowerInvariant() : null;

    private static bool TryInventory(JsonElement data, string property, string flag, out List<AttachmentInfo> items, out bool known)
    {
        items = [];
        var isInline = property == "inline";
        var value = InventoryFlag(data, flag);
        var present = data.TryGetProperty(property, out var array);
        known = present || value is "0" or "false";
        if (value is not (null or "0" or "1" or "false" or "true")) return false;
        if (!present) return value is not ("1" or "true");
        if (array.ValueKind != JsonValueKind.Array) return false;
        if (value is "1" or "true" && array.GetArrayLength() == 0 || value is "0" or "false" && array.GetArrayLength() > 0) return false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) return false;
            var id = Identifier(item, "attachmentId");
            var cid = isInline ? String(item, "cid") : null;
            var name = String(item, "attachmentName", "fileName");
            if (id is null || !ValidId(id) || isInline && (cid!.Length is 0 or > 512 || ReplyContentExtractor.NormalizeContentId(cid).Length == 0 || cid.Any(char.IsControl)) ||
                name.Length is 0 or > 255 || name.Contains('\0') || SafeName(name) != name || !seen.Add(cid is null ? id : ReplyContentExtractor.NormalizeContentId(cid))) return false;
            long? size = null;
            if (item.TryGetProperty("attachmentSize", out _))
            {
                if (!long.TryParse(Identifier(item, "attachmentSize"), out var length) || length < 0) return false;
                size = length;
            }
            items.Add(new(id, cid, name, String(item, "contentType", "mimeType"), size));
        }
        return true;
    }

    private static bool SuccessEnvelope(JsonElement envelope) => envelope.ValueKind == JsonValueKind.Object &&
        envelope.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object && Identifier(status, "code") == "200";

    private static bool OptionalIdentity(JsonElement data, string name, string expected) => !data.TryGetProperty(name, out _) || Identifier(data, name) == expected;

    public Task<ZohoReplyImagesResult> GetReplyImagesAsync(string accountId, string folderId, string messageId, CancellationToken ct) => GetReplyImagesAsync(accountId, folderId, messageId, null, ct);

    public async Task<ZohoReplyImagesResult> GetReplyImagesAsync(string accountId, string folderId, string messageId, string? body, CancellationToken ct)
    {
        var images = new List<ZohoReplyImagePayload>();
        try
        {
            if (!ValidId(accountId) || !ValidId(folderId) || !ValidId(messageId)) return new(images, "invalid_id");
            var root = $"{options.BaseUrl.TrimEnd('/')}/api/accounts/{Uri.EscapeDataString(accountId)}/folders/{Uri.EscapeDataString(folderId)}/messages/{Uri.EscapeDataString(messageId)}";
            using var metadata = new HttpRequestMessage(HttpMethod.Get, root + "/attachmentinfo?includeInline=true");
            metadata.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", await tokens.GetAsync(ct));
            using var response = await http.SendAsync(metadata, HttpCompletionOption.ResponseHeadersRead, ct);
            var references = InlineReferences(body ?? "").ToArray();
            if (!response.IsSuccessStatusCode)
            {
                foreach (var reference in references)
                    images.Add(await FetchImage("inline", null, reference.ContentId, reference.FileName, root + "/inline?contentId=" + Uri.EscapeDataString(reference.ContentId) + "&fileName=" + Uri.EscapeDataString(reference.FileName), ct));
                return new(images, images.Count > 0 ? null : "provider_http_failure");
            }
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return new(images, "invalid_metadata");
            var referencedCids = references.Select(x => x.ContentId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (data.TryGetProperty("inline", out var inline) && inline.ValueKind == JsonValueKind.Array)
                foreach (var item in inline.EnumerateArray())
                {
                    var cid = String(item, "cid"); var name = SafeName(String(item, "attachmentName"));
                    // Empty body is legacy metadata-only mode; supplied body is source of truth for inline CIDs.
                    if (ValidImage(name, null) && cid.Length > 0 && (body is null || referencedCids.Contains(cid)))
                        images.Add(await FetchImage("inline", null, cid, name, root + "/inline?contentId=" + Uri.EscapeDataString(cid) + "&fileName=" + Uri.EscapeDataString(name), ct));
                }
            foreach (var reference in references)
                if (!images.Any(x => string.Equals(x.ContentId, reference.ContentId, StringComparison.OrdinalIgnoreCase)))
                    images.Add(await FetchImage("inline", null, reference.ContentId, reference.FileName, root + "/inline?contentId=" + Uri.EscapeDataString(reference.ContentId) + "&fileName=" + Uri.EscapeDataString(reference.FileName), ct));
            if (data.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
                foreach (var item in attachments.EnumerateArray())
                {
                    var id = String(item, "attachmentId"); var name = SafeName(String(item, "attachmentName", "fileName")); var type = String(item, "contentType", "mimeType");
                    if (ValidImage(name, type) && id.Length > 0) images.Add(await FetchImage("attachment", id, null, name, root + "/attachments/" + Uri.EscapeDataString(id), ct, type));
                }
            return new(images);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (JsonException) { return new(images, "invalid_metadata"); }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { log.LogWarning("Zoho reply images unavailable: {ErrorType}.", ex.GetType().Name); return new(images, "provider_unavailable"); }
    }

    private async Task<ZohoReplyImagePayload> FetchImage(string kind, string? id, string? cid, string name, string url, CancellationToken ct, string? type = null, AttachmentInfo? verified = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url); request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", await tokens.GetAsync(ct));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return new(kind, id, cid, name, type, [], "provider_http_failure");
            if (response.Content.Headers.ContentLength > SourceConverter.MaxInputBytes ||
                verified?.Size > SourceConverter.MaxInputBytes)
                return new(kind, id, cid, name, type, [], "invalid_image_response");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > SourceConverter.MaxInputBytes)
                    return new(kind, id, cid, name, type, [], "invalid_image_response");
                buffer.Write(chunk, 0, read);
            }
            var bytes = buffer.ToArray();
            if (verified != null && (!SourceImageFormats.Supported(SourceConverter.Sniff(bytes, null)) ||
                verified.Size is long size && bytes.LongLength != size ||
                response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() is "application/json" or "text/html" or "application/problem+json"))
                return new(kind, id, cid, name, type, [], "invalid_image_response");
            var responseType = response.Content.Headers.ContentType?.MediaType ?? type;
            // Zoho can return application/octet-stream for an intact image. Use the sniffed
            // raster MIME for a generic verified response; preserve specific MIME conflicts.
            if (verified != null)
                responseType = ReplyDbImage.NormalizeRasterMime(responseType, SourceConverter.Sniff(bytes, null));
            return new(kind, id, cid, name, responseType, bytes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (HttpRequestException) { return new(kind, id, cid, name, type, [], "provider_unavailable"); }
    }

    private static bool ValidId(string value) => long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0;
    private static string String(JsonElement item, params string[] names) => names.Select(n => item.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
    private static string SafeName(string value) => Path.GetFileName(value.Replace('\\', '/'));
    private static IEnumerable<(string ContentId, string FileName)> InlineReferences(string body)
    {
        var reply = Regex.Split(body ?? "", "(?is)<blockquote|(?m)^On .+wrote:").FirstOrDefault() ?? "";
        foreach (Match match in Regex.Matches(reply, "(?i)src\\s*=\\s*[\\\"']?(/mail/ImageDisplay\\?[^\\\"' >]+)"))
        {
            var url = WebUtility.HtmlDecode(match.Groups[1].Value);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url[(url.IndexOf('?') + 1)..]);
            var cid = query.TryGetValue("cid", out var value) ? value.ToString() : "";
            var file = query.TryGetValue("f", out var name) ? Path.GetFileName(name.ToString()) : "image.png";
            if (cid.Length > 0 && ValidImage(file, null)) yield return (cid, file);
        }
    }

    private static bool ValidImage(string name, string? type) => SourceImageFormats.FromMime(type) != null || SourceImageFormats.FromExtension(Path.GetExtension(name)) != null;

    public async Task<Stream> DownloadAttachmentAsync(string id, CancellationToken ct)
    {
        try
        {
            options.Validate();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.BaseUrl.TrimEnd('/')}/api/accounts/{Uri.EscapeDataString(options.AccountId)}/messages/attachments/{Uri.EscapeDataString(id)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", await tokens.GetAsync(ct));
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) { response.Dispose(); return Stream.Null; }
            return await response.Content.ReadAsStreamAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            log.LogWarning("Zoho attachment unavailable: {ErrorType}.", ex.GetType().Name);
            return Stream.Null;
        }
    }
    public async Task<ZohoMailResult> ReplyAsync(string messageId, string subject, string body, CancellationToken ct)
    {
        try
        {
            options.Validate();
            if (string.IsNullOrWhiteSpace(messageId) || subject.Contains('\r') || subject.Contains('\n') || body.Length > 262_144) return new(false, "invalid_reply");
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{options.BaseUrl.TrimEnd('/')}/api/accounts/{Uri.EscapeDataString(options.AccountId)}/messages/{Uri.EscapeDataString(messageId)}/reply");
            request.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", await tokens.GetAsync(ct));
            request.Content = JsonContent.Create(new { subject, content = body, mailFormat = "html" });
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return new(false, "provider_http_failure");
            return new(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            log.LogWarning("Zoho reply unavailable: {ErrorType}.", ex.GetType().Name);
            return new(false, "provider_unavailable");
        }
    }
    public static string ParseInboundBody(JsonElement x, int maxBodyBytes)
    {
        var content = Get(x, "content");
        var body = content.Length > 0 ? content : System.Net.WebUtility.HtmlDecode(Get(x, "summary"));
        return body[..Math.Min(body.Length, maxBodyBytes)];
    }

    private static string Get(JsonElement x, string name) => x.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static string? GetNullable(JsonElement x, string name) => Get(x, name) is { Length: > 0 } value ? value : null;
    private static string? Identifier(JsonElement x, string name) => x.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _)
        ? value.GetRawText() : GetNullable(x, name);
}
