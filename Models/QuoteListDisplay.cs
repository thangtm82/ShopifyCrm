using System.Text;
using System.Text.Json;

namespace ShopifyCrm.Models;

// Display only: explicit labels, never field-order guesses or HTML/URL construction.
public static class QuoteListDisplay
{
    public static string FullName(QuoteRecord quote)
        => OrMissing(string.Join(" ", new[] { Field(quote, "FirstName", "First Name"), Field(quote, "LastName", "Last Name") }.Where(x => x != "—")));

    public static string Field(QuoteRecord quote, params string[] labels)
        => OrMissing(Limit(string.Join("; ", quote.Responses.OrderBy(x => x.Position).ThenBy(x => x.Id)
            .Where(x => labels.Any(label => string.Equals(x.Label?.Trim(), label, StringComparison.OrdinalIgnoreCase)))
            .Select(x => ValueText(x.Value)).Where(x => x.Length > 0))));

    public static string Attachments(QuoteRecord quote)
        => quote.Files.Count == 0 ? "—" : $"{quote.Files.Count}: " + Limit(string.Join("; ", quote.Files.OrderBy(x => x.Position).ThenBy(x => x.Id)
            .Select(x => string.IsNullOrWhiteSpace(x.OriginalFilename) ? "(không có tên)" : x.OriginalFilename.Trim())));

    public static string? ImageUrl(QuoteFileRecord file)
    {
        var url = file.Url;
        if (string.IsNullOrWhiteSpace(url) || url != url.Trim() || url.Any(char.IsControl) || url.Contains('\\') ||
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length > 0 || url[8..].Split('/', '?', '#')[0].Contains('@')) return null;

        // ponytail: metadata-only raster previews; browser decode handles failures. No server fetch or SVG preview.
        static bool Raster(string value) => value.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".avif" or ".bmp";
        var filenameExtension = Path.GetExtension(file.OriginalFilename ?? "");
        var urlExtension = Path.GetExtension(Uri.UnescapeDataString(uri.AbsolutePath));
        if ((filenameExtension.Length > 0 && !Raster(filenameExtension)) || (urlExtension.Length > 0 && !Raster(urlExtension))) return null;
        var rasterKind = file.Kind?.Trim().ToLowerInvariant() is "image/jpeg" or "image/png" or "image/gif" or "image/webp" or "image/avif" or "image/bmp";
        if (!rasterKind && (file.Kind?.Contains('/') == true || file.Kind?.Trim().ToLowerInvariant() is "svg" or "html" or "pdf")) return null;
        return Raster(filenameExtension) || Raster(urlExtension) || rasterKind ? url : null;
    }

    // ponytail: list previews cap at 500 characters; full stored values remain in Details.
    static string Limit(string text) => text.Length <= 500 ? text : text[..500] + "…";
    static string OrMissing(string text) => string.IsNullOrWhiteSpace(text) ? "—" : text.Trim();

    public static string ValueText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        try
        {
            using var json = JsonDocument.Parse(value);
            var text = new StringBuilder();
            Append(json.RootElement, text, 0);
            return Limit(text.ToString().Trim());
        }
        catch (JsonException) { return Limit(value.Trim()); }
    }
    static void Append(JsonElement value, StringBuilder text, int depth)
    {
        if (text.Length > 500) return;
        if (depth > 16) { text.Append("…"); return; }
        switch (value.ValueKind)
        {
            case JsonValueKind.Null: case JsonValueKind.Undefined: return;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    if (text.Length > 500) break;
                    var child = new StringBuilder(); Append(item, child, depth + 1);
                    if (child.Length == 0) continue;
                    if (text.Length > 0) text.Append("; ");
                    text.Append(child);
                }
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    if (text.Length > 500) break;
                    var child = new StringBuilder(); Append(property.Value, child, depth + 1);
                    if (child.Length == 0) continue;
                    if (text.Length > 0) text.Append("; ");
                    text.Append(Limit(property.Name)).Append(": ").Append(child);
                }
                break;
            case JsonValueKind.String: text.Append(Limit(value.GetString()!.Trim())); break;
            default: text.Append(Limit(value.GetRawText())); break;
        }
    }
}
