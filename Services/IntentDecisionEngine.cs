using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public enum IntentDecision { CREATE_MOCKUP, KEEP_UNCHANGED }

public sealed record IntentDecisionResult(IntentDecision Decision, bool CreateMockup, bool UpdateProduct, bool CreateTechnicalDrawing, bool DisableReminders, bool Terminal, string Reason);

public static class IntentDecisionEngine
{
    private static readonly HashSet<string> Known = ["DESIGN_CHANGE", "COLOR_CHANGE", "LOGO_CHANGE", "SIZE_CHANGE", "PRICE_INQUIRY", "PRICE_NEGOTIATION", "TECHNICAL_INQUIRY", "DESIGN_CLARIFICATION", "SHIPPING_INQUIRY", "GENERAL_INQUIRY", "PURCHASE_CONFIRMATION", "REJECTION", "NOT_INTERESTED", "VIDEO_REQUEST", "UNCLEAR"];
    public static string Normalize(string? intent) => intent?.Trim() switch
    {
        "create_mockup" or "modify_mockup" => "DESIGN_CHANGE",
        "approve" => "PURCHASE_CONFIRMATION",
        "stop" => "REJECTION",
        "question" => "GENERAL_INQUIRY",
        "no_action" => "UNCLEAR",
        var x when x is not null && Known.Contains(x) => x,
        _ => "UNCLEAR"
    };
    public static IntentDecisionResult Decide(string? intent, bool quoteAvailable, bool providerFailure = false, bool missingReplyData = false)
    {
        var normalized = Normalize(intent);
        if (providerFailure) return Keep("provider_failure");
        if (!quoteAvailable) return Keep("quote_required");
        if (missingReplyData) return Keep("missing_reply_data");
        return DecideCore(normalized);
    }

    // Reply analysis has no dependency on an original quote.
    public static IntentDecisionResult DecideReply(string? intent)
    {
        var normalized = Normalize(intent);
        return normalized == "SIZE_CHANGE"
            ? new(IntentDecision.CREATE_MOCKUP, true, false, false, false, false, "size_change")
            : DecideCore(normalized) with { CreateTechnicalDrawing = false };
    }

    private static IntentDecisionResult DecideCore(string normalized) =>
        normalized is "DESIGN_CHANGE" or "LOGO_CHANGE" or "COLOR_CHANGE"
            ? new(IntentDecision.CREATE_MOCKUP, true, false, normalized is "DESIGN_CHANGE" or "LOGO_CHANGE", false, false, normalized.ToLowerInvariant())
            : Keep(normalized == "UNCLEAR" ? "unclear_intent" : normalized.ToLowerInvariant());

    private static IntentDecisionResult Keep(string reason) => new(IntentDecision.KEEP_UNCHANGED, false, false, false, false, false, reason);
}
