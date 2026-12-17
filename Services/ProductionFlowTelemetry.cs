using Microsoft.Extensions.Logging;

namespace ShopifyCrm.Services;

// Single logging boundary for production conversation flow. Values are bounded categories/counts only.
public sealed record ProductionFlowTelemetryEvent(DateTime Timestamp, string Stage, string Outcome, string CorrelationId, string Category, string State, int Count, string Intent, decimal? Confidence, bool? ManualReview, string Decision, string Action);

public static class ProductionFlowTelemetry
{
    // Test seam captures same bounded event emitted to production logger; null in production.
    public static Action<ProductionFlowTelemetryEvent>? Sink { get; set; }
    public const string Template = "Production flow {Stage} {Outcome} correlation {CorrelationId} category {Category} state {State} count {Count} providerMessageIdPresent {ProviderMessageIdPresent} threadIdPresent {ThreadIdPresent} intent {Intent} confidence {Confidence} manualReview {ManualReview} decision {Decision} action {Action}.";
    private static readonly HashSet<string> Stages = new(StringComparer.Ordinal)
    {
        "mockup-generation", "outbound-email", "inbound-poll", "conversation-match", "analysis", "decision-action", "revision-publish", "thread-reply", "terminal-reminder"
    };
    private static readonly HashSet<string> Outcomes = new(StringComparer.Ordinal) { "started", "succeeded", "failed", "skipped", "uncertain" };
    private static readonly HashSet<string> States = new(StringComparer.Ordinal) { "Unavailable", "not_persisted", "Pending", "Analyzing", "WaitingHuman", "WaitingCustomer", "MockupQueued", "Approved", "Closed", "Failed", "Sent", "Uncertain" };
    private static readonly HashSet<string> Decisions = new(StringComparer.Ordinal) { "Unavailable", "not_persisted", "manual_review", "ask_clarification", "close", "purchase_instructions", "waiting_customer", "create_mockup" };
    private static readonly HashSet<string> Intents = new(StringComparer.Ordinal) { "Unavailable", "purchase", "quote", "revision", "question", "complaint", "unknown" };
    private static readonly HashSet<string> Actions = new(StringComparer.Ordinal) { "Unavailable", "not_persisted", "create_mockup", "publish_revision", "send_reply", "reminder", "close" };

    public static void Write(ILogger log, string stage, string outcome, string correlationId, string category,
        string state = "Unavailable", int count = 0, bool providerMessageIdPresent = false, bool threadIdPresent = false,
        string intent = "Unavailable", decimal? confidence = null, bool? manualReview = null,
        string decision = "Unavailable", string action = "Unavailable")
    {
        if (!Stages.Contains(stage) || !Outcomes.Contains(outcome)) return;
        var safeCorrelation = correlationId.Length is > 0 and <= 80 && correlationId.All(c => char.IsLetterOrDigit(c) || c is ':' or '-' or '_') ? correlationId : "redacted";
        var safeCategory = category.Length is > 0 and <= 64 && category.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') ? category : "redacted";
        var safeState = States.Contains(state) ? state : "Unavailable";
        var safeCount = Math.Clamp(count, 0, 100000);
        var safeIntent = Intents.Contains(intent) ? intent : "Unavailable";
        var safeDecision = Decisions.Contains(decision) ? decision : "Unavailable";
        var safeAction = Actions.Contains(action) ? action : "Unavailable";
        var safeConfidence = confidence is >= 0 and <= 1 ? confidence : null;
        log.LogInformation(Template, stage, outcome, safeCorrelation, safeCategory, safeState, safeCount, providerMessageIdPresent, threadIdPresent, safeIntent, safeConfidence, manualReview, safeDecision, safeAction);
        Sink?.Invoke(new(DateTime.UtcNow, stage, outcome, safeCorrelation, safeCategory, safeState, safeCount, safeIntent, safeConfidence, manualReview, safeDecision, safeAction));
    }
}
