using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShopifyCrm.Services;

public sealed record ReplyReferenceImage(long Id, string Sha256);

// References are persisted, message-scoped database identities, never URLs or AI-suggested paths.
public static class ReplyMockupPolicy
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex FontChange = new(@"\b(?:change|switch|replace|modify|update|use|try|choose|đổi|thay\s+đổi|thay|chỉnh\s+sửa|dùng|sử\s+dụng)\s+(?:(?:the|a|an|my|our|logo(?:['’]s)?|new|different|another|original|current|một|chữ)\s+){0,4}(?:fonts?|typefaces?|typography|phông(?:\s+chữ)?|kiểu\s+chữ|cursive|sans[- ]serif|script)\b|\b(?:fonts?|typefaces?|phông\s+chữ|kiểu\s+chữ)\s+(?:change|different|mới|khác)\b", Options, TimeSpan.FromMilliseconds(250));

    public static bool HasFontChange(string text) => FontChange.IsMatch(text);

    public static ZohoReplyImagePayload[] SelectReferenceImages(LatestReply latest, IReadOnlyList<ZohoReplyImagePayload> verifiedImages) =>
        verifiedImages.Where(i => i.Kind == "attachment" ||
            i.Kind == "inline" && i.ContentId is { } cid &&
            latest.InlineContentIds.Contains(ReplyContentExtractor.NormalizeContentId(cid))).ToArray();

    public static string? OriginalLogoType(string? document)
    {
        if (document is null) return null;
        try
        {
            using var json = JsonDocument.Parse(document);
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("plan", out var plan) && plan.ValueKind == JsonValueKind.Object &&
                plan.TryGetProperty("logoType", out var type) && type.ValueKind == JsonValueKind.String &&
                type.GetString() is "text" or "custom") return type.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    public static int? OriginalSelectedSize(string? document, string? logoType)
    {
        if (document is null) return null;
        try
        {
            using var json = JsonDocument.Parse(document);
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("plan", out var plan) && plan.ValueKind == JsonValueKind.Object &&
                plan.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number &&
                size.TryGetDecimal(out var inches) && inches == decimal.Truncate(inches) && inches is > 0 and <= int.MaxValue &&
                ProductPricingPolicy.GetSupportedSizes(logoType).Contains((int)inches))
                return (int)inches;
        }
        catch (JsonException) { }
        return null;
    }

    public static bool ValidReferences(IReadOnlyList<ReplyReferenceImage> references) =>
        references.All(r => r is not null && r.Id > 0 && r.Sha256 is { Length: 64 } && r.Sha256.All(Uri.IsHexDigit)) &&
        references.Select(r => r.Id).Distinct().Count() == references.Count;

    public const string AnalysisInstruction = """
        Decide the intent ONLY from the newest customer's text (earlier turns are context).
        An explicit request to create a new mockup/version, revise design or layout, change color, brightness, glow or lighting is actionable even without exact color values or with a reference image. Classify color/lighting changes as COLOR_CHANGE, other design revisions as DESIGN_CHANGE. Use SIZE_CHANGE if the customer requests a new overall sign dimension, even alongside other changes.
        An explicitly requested font/typeface change is DESIGN_CHANGE for a text-only logo; if its original logo type is custom or unknown, require human review for the font change. Preserve the original logo's wording, punctuation, icons and other unrequested properties. For a clear request to create a new version without exact details, put the explicit request in requestedChanges rather than leaving it blank.
        Attachments are supplementary visual references. Their existence, filename or content NEVER establishes a design-change intent or a LOGO_CHANGE. Choose LOGO_CHANGE only for an explicit text request to replace the logo/artwork itself; require human review for replacement. Images without actionable text must not request a new mockup.
        Do not require manual review merely because a reference image is mentioned, unavailable to this text classifier, or contains a different logo. If the text expressly requests a change, decide based on that text; exact visual interpretation and reference availability belong to the downstream mockup flow. Do not invent colors, fonts or other details; preserve the customer's wording for the requested change. The app records validated reference IDs separately. Return imageReferences as an empty array.
        """;

}
