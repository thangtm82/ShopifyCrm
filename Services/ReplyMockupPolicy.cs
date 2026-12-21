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

    public static bool ValidReferences(IReadOnlyList<ReplyReferenceImage> references) =>
        references.All(r => r is not null && r.Id > 0 && r.Sha256 is { Length: 64 } && r.Sha256.All(Uri.IsHexDigit)) &&
        references.Select(r => r.Id).Distinct().Count() == references.Count;

    public const string AnalysisInstruction = """
        Decide whether a new neon-sign mockup is requested ONLY from the newest customer's text (earlier turns are context). Do not require an existing quote, quote ID, product or original logo.
        An explicit request to create a new mockup/version, revise design or layout, change color, brightness, glow or lighting is actionable even without exact color values or with a reference image. Classify color/lighting changes as COLOR_CHANGE, other design revisions as DESIGN_CHANGE. Use SIZE_CHANGE if the customer requests a new overall sign dimension, even alongside other changes.
        An explicitly requested font/typeface change is DESIGN_CHANGE for a text-only logo. If the text explicitly establishes that the logo is not text-only, require human review for the font change; otherwise do not require review merely because the logo type is unknown. The downstream flow validates logo type. Preserve the original logo's wording, punctuation, icons and other unrequested properties. For a clear request to create a new version without exact details, put the explicit request in requestedChanges rather than leaving it blank.
        Attachments are supplementary visual references. Their existence, filename or content NEVER establishes a design-change intent or a LOGO_CHANGE. Choose LOGO_CHANGE only for an explicit text request to replace an existing logo/artwork itself; require human review for replacement. A request to make a new sign/mockup using supplied artwork is DESIGN_CHANGE, not LOGO_CHANGE. Images without actionable text must not request a new mockup.
        A request only to create/edit a video (including a reply to a marketing email) is VIDEO_REQUEST, not a request for a neon-sign mockup. If the newest text separately and explicitly requests a new neon-sign mockup, classify that mockup request instead.
        Do not require manual review merely because a reference image is mentioned, unavailable to this text classifier, or contains a different logo. If the text expressly requests a change, decide based on that text; exact visual interpretation and reference availability belong to the downstream mockup flow. Do not invent colors, fonts or other details; preserve the customer's wording for the requested change. The app records validated reference IDs separately. Return imageReferences as an empty array.
        """;

}
