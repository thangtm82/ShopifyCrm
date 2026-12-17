using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed record ProductionFlowTelemetryRow(string Marker, string Outcome, DateTime Timestamp, string CorrelationId, string Category, string State, int Count);
public enum ProductionFlowTelemetryReadState { Loading, Empty, Ready, Error }
public sealed record ProductionFlowTelemetryReadback(ProductionFlowTelemetryReadState State, IReadOnlyList<ProductionFlowTelemetryRow> Rows, string? ErrorCategory)
{
    public static ProductionFlowTelemetryReadback Loading() => new(ProductionFlowTelemetryReadState.Loading, [], null);
    public static ProductionFlowTelemetryReadback Empty() => new(ProductionFlowTelemetryReadState.Empty, [], null);
    public static ProductionFlowTelemetryReadback Error(string category) => new(ProductionFlowTelemetryReadState.Error, [], category);
}

// Read-only projection of already persisted, sanitized timeline rows. Never reads raw logs or payloads.
public static class ProductionFlowTelemetryPanel
{
    public const int MaxRows = 50;
    private static readonly string[] Categories = ["product-creation", "outbound-email", "inbound-reply", "content-analysis"];
    private static readonly HashSet<string> Outcomes = new(StringComparer.Ordinal)
        { "started", "succeeded", "queued", "passed", "failed", "uncertain", "skipped", "completed", "processed" };
    private static readonly HashSet<string> FilterStages = new(Categories, StringComparer.Ordinal);

    public static ProductionFlowTelemetryReadback Readback(QuoteRecord? quote, string? stage = null, string? outcome = null)
    {
        if (quote is null) return ProductionFlowTelemetryReadback.Error("quote_not_found");
        try
        {
            var rows = Read(quote, stage, outcome);
            return rows.Count == 0 ? ProductionFlowTelemetryReadback.Empty() : new(ProductionFlowTelemetryReadState.Ready, rows, null);
        }
        catch (InvalidOperationException) { return ProductionFlowTelemetryReadback.Error("invalid_persisted_telemetry"); }
        catch (FormatException) { return ProductionFlowTelemetryReadback.Error("invalid_persisted_telemetry"); }
    }

    public static IReadOnlyList<ProductionFlowTelemetryRow> Read(QuoteRecord quote, string? stage = null, string? outcome = null)
    {
        if (stage is not null && !FilterStages.Contains(stage)) return [];
        if (outcome is not null && !Outcomes.Contains(outcome)) return [];
        var entries = quote.History.Select(row => (row, entry: JobTimeline.Read(row)))
            .Where(x => x.entry is not null && Outcomes.Contains(x.entry.Outcome))
            .OrderByDescending(x => x.row.ChangedAt).ThenByDescending(x => x.row.Id).ToArray();
        var creation = entries.FirstOrDefault(x => x.entry!.Stage == "creation");
        var email = entries.FirstOrDefault(x => x.entry!.Stage == "outbound-email");
        var poll = entries.FirstOrDefault(x => x.entry!.Stage == "inbound-poll");
        var match = entries.FirstOrDefault(x => x.entry!.Stage == "conversation-match");
        var analysis = entries.FirstOrDefault(x => x.entry!.Stage == "analysis");
        var replyExists = match.entry?.Outcome == "succeeded" || (poll.entry?.Outcome == "succeeded" && poll.entry.Count > 0);
        var projected = new List<ProductionFlowTelemetryRow>();
        void Add(string category, (QuoteStatusChange row, JobTimeline.Entry? entry) item, string state, string reason)
        {
            if (item.entry is null) return;
            projected.Add(new(category, reason, item.row.ChangedAt, "quote-" + quote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "persisted", state, item.entry.Count ?? 0));
        }
        if (creation.entry is not null) Add("product-creation", creation, SafeResultState(creation.entry.Outcome), creation.entry.Outcome);
        if (email.entry is not null) Add("outbound-email", email, email.entry.ProviderMessageIdPresent == true && email.entry.Outcome == "succeeded" ? "Sent" : "Uncertain", email.entry.ProviderMessageIdPresent == true && email.entry.Outcome == "succeeded" ? "succeeded" : email.entry.Outcome == "uncertain" ? "uncertain" : "failed");
        if (poll.entry is not null || match.entry is not null)
        {
            var item = poll.entry is { Outcome: "failed" or "uncertain" } ? poll : match.entry is not null ? match : poll;
            Add("inbound-reply", item, "Unavailable", item.entry!.Outcome == "succeeded" && replyExists ? "exists" : item.entry!.Outcome == "succeeded" ? "not_exists" : item.entry!.Outcome);
        }
        if (replyExists)
        {
            if (analysis.entry is not null) Add("content-analysis", analysis, SafeResultState(analysis.entry.Outcome), analysis.entry.Outcome);
            else if (match.entry is not null) projected.Add(new("content-analysis", "Unavailable", match.row.ChangedAt, "quote-" + quote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "persisted", "Unavailable", 0));
        }
        return projected.Where(x => (stage is null || x.Marker == stage) && (outcome is null || x.Outcome == outcome)).Take(MaxRows).ToArray();
    }

    private static string SafeResultState(string outcome) => outcome switch
    {
        "succeeded" => "Succeeded",
        "failed" => "Failed",
        _ => "Unavailable"
    };
}
