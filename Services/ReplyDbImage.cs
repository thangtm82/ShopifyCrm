using System.Globalization;
using System.Text.RegularExpressions;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

// Internal storage locator, not a network URL. Pin the bytes and keep the original
// five-field file schema. Incomplete is a legacy inventory hint, not proof that
// an individual image is invalid. Retain parsing for existing immutable payloads.
public sealed record ReplyDbImage(long Id, string Filename, string Sha256, bool Incomplete)
{
    private const string Prefix = "db://zoho-reply-images/";
    private static readonly Regex Locator = new(@"\Adb://zoho-reply-images/(?<id>[1-9][0-9]{0,18})/(?<name>[^/?#]+)\?sha256=(?<hash>[0-9a-f]{64})(?<partial>&incomplete=1)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public static bool IsInternal(string? url) => url?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    public string Url => Prefix + Id.ToString(CultureInfo.InvariantCulture) + "/" + Uri.EscapeDataString(Filename) +
        "?sha256=" + Sha256.ToLowerInvariant() + (Incomplete ? "&incomplete=1" : "");

    public static string SafeFilename(string? name, string fallback)
    {
        var value = Path.GetFileName((name ?? "").Replace('\\', '/')).Trim();
        return ValidFilename(value) ? value : fallback;
    }

    private static bool ValidFilename(string value) => value.Length is > 0 and <= 255 &&
        value != "." && value != ".." && value == value.Trim() &&
        !value.Any(c => char.IsControl(c) || char.IsSurrogate(c) || c is '/' or '\\');

    public static bool TryParse(string? url, out ReplyDbImage? reference)
    {
        reference = null;
        if (url is null || url.Length > 4096) return false;
        var match = Locator.Match(url);
        if (!match.Success || !long.TryParse(match.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return false;
        var name = Uri.UnescapeDataString(match.Groups["name"].Value);
        if (!ValidFilename(name)) return false;
        var parsed = new ReplyDbImage(id, name, match.Groups["hash"].Value, match.Groups["partial"].Success);
        if (!string.Equals(parsed.Url, url, StringComparison.Ordinal)) return false;
        reference = parsed;
        return true;
    }

    public static bool TryMessageId(string? key, out long messageId)
    {
        messageId = 0;
        if (key?.StartsWith(QuoteRecord.ReplyRequoteKeyPrefix, StringComparison.Ordinal) != true) return false;
        var suffix = key[QuoteRecord.ReplyRequoteKeyPrefix.Length..];
        return long.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out messageId) &&
            messageId > 0 && suffix == messageId.ToString(CultureInfo.InvariantCulture);
    }

    public static bool IsMappedQuote(QuoteRecord quote) => quote.IsReplyRequote && quote.Type == "re_design" &&
        TryMessageId(quote.RequoteIdempotencyKey, out _);

    public static string? ExtensionForMime(string? mime) => mime?.Trim().ToLowerInvariant() switch
    {
        "image/png" => ".png", "image/jpeg" => ".jpg", "image/webp" => ".webp", _ => null
    };

    public static bool IsGenericMime(string? mime) => string.IsNullOrWhiteSpace(mime) ||
        string.Equals(mime.Trim(), "application/octet-stream", StringComparison.OrdinalIgnoreCase);

    // A generic transport MIME says nothing about the actual encoding. Only infer a
    // supported raster from magic bytes; never override a specific conflicting MIME.
    public static string NormalizeRasterMime(string? mime, string actualFormat) =>
        IsGenericMime(mime) ? actualFormat switch
        {
            "png" => "image/png",
            "jpg" => "image/jpeg",
            "webp" => "image/webp",
            _ => "application/octet-stream"
        } : mime!;

    public static string RasterExtension(string? name)
    {
        var ext = Path.GetExtension(name ?? "").ToLowerInvariant();
        return ext == ".jpeg" ? ".jpg" : ext;
    }

    public static bool Eligible(QuoteFileRecord file)
    {
        if (file.Kind != "customer_upload" || !TryParse(file.Url, out var source) || source == null) return false;
        var ext = RasterExtension(source.Filename);
        var original = RasterExtension(file.OriginalFilename);
        return (ext is ".png" or ".jpg" or ".webp") && (original.Length == 0 || original == ext);
    }
}
