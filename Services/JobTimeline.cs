using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

// Separate actor namespace in existing append-only history; never changes business status.
public static class JobTimeline
{
    public const string Actor = "JobTimeline/v1";
    public sealed record Signal(string Stage, string Outcome, int? Slot = null);
    public sealed record Entry(string Stage, string Outcome, int? Slot = null, int? Attempt = null,
            int? Score = null, string? Code = null, int? HttpStatus = null, string? Step = null, string? Field = null, string? Rule = null, long? Line = null, long? BytePosition = null, long? JobId = null, string? MatchedTerm = null, string[]? RuleCodes = null, string[]? InitialRuleCodes = null, ListingFinding[]? RuleFindings = null, ListingFinding[]? InitialRuleFindings = null,
            bool? CorrelationIdPresent = null, bool? ThreadIdPresent = null, bool? ProviderMessageIdPresent = null, int? Count = null, string? IdempotencyKey = null);
    static readonly HashSet<string> Stages = new(StringComparer.Ordinal) { "import", "sync", "enqueue", "plan", "description", "generation", "verification", "images", "creation", "token", "collections", "stagedUploadsCreate", "size-guide-upload", "upload", "productSet", "publication", "publications", "publishablePublish", "completed", "mockup-generation", "outbound-email", "inbound-poll", "conversation-match", "analysis", "decision-action", "revision-publish", "thread-reply", "terminal-reminder" };
    static readonly HashSet<string> Outcomes = new(StringComparer.Ordinal) { "started", "succeeded", "queued", "review", "clarification", "passed", "failed", "skipped", "uncertain", "completed", "processed" };
    static readonly HashSet<string> Codes = new(StringComparer.Ordinal) { "http_error", "transport_error", "cancelled_or_timeout", "invalid_response", "invalid_json", "graphql_errors", "user_errors", "invalid_targets", "unsafe_default_headers", "missing_or_invalid_token", "operation_not_complete", "missing_or_invalid_product", "unexpected_product_status", "online_store_missing", "online_store_ambiguous", "invalid_pagination", "publication_not_confirmed", "collection_missing", "collection_ambiguous", "collection_membership_needs_review", "collection_targets_missing_or_invalid", "authentication_failed", "upload_reservation_failed", "upload_failed", "upload_processing_failed", "generation_request_failed", "download_link_missing", "poll_failed", "poll_timeout", "invalid_output_or_source", "transport_or_download_failed", "artifact_io_or_download_failed", "provider_timeout", "generation_failed_reconcile", "invalid_job_or_response", "configuration_invalid", "unexpected_failure_reconcile", "visual_check_failed", "image_attempts_exhausted", "in_flight_reconcile", "customer_email_missing_or_invalid", "source_conversion_failed", "validation_exhausted", "unsafe_url", "file_missing", "empty_bytes", "byte_limit", "unsupported_raster", "unsafe_svg", "source_format_mismatch", "dimensions", "design_too_small", "decode_failed", "png_signature", "png_header", "decoded_dimensions", "artifact_io", "provider_confirmed", "provider_failure", "provider_message_id_missing", "poll_complete", "thread_match", "missing_conversation", "reconciled", "duplicate", "already_claimed", "reply", "transport_failure", "reply_source_missing", "reply_source_limit", "reply_source_invalid", "reply_source_rejected", "reply_no_usable_source", "reply_image_invalid_mime", "reply_image_size_mismatch", "reply_image_hash_mismatch", "reply_image_format_mismatch" };
    static readonly HashSet<string> Steps = new(StringComparer.Ordinal) { "job-read", "source-download", "source-prepare", "planning-request", "description-request", "description-policy", "plan-parse", "plan-validate", "plan-policy", "generation-reference", "generation-request", "generation-output", "verification-request", "verification-parse", "queue-product", "deserialize", "eligibility", "load-quote", "customer-email", "logo-name", "load-artifacts", "select-images", "resolve-shopify", "prepare-claim", "claim", "attach", "creation-timeline", "quote-workflow", "shopify-create", "record-result", "save-product", "generation-auth", "generation-upload-reservation", "generation-upload", "generation-upload-processing", "generation-poll", "generation-download", "publication-preflight", "publication-provider", "publication-save", "source-selection" };
    static readonly HashSet<string> Fields = new(new[] { "json", "status", "title", "description", "size", "room", "roomReasonVi", "changesVi", "clarificationQuestion", "content", "score", "passed", "failures", "source", "artifact", "choices", "choices[0]", "message", "authentication", "upload", "conversation" }.Concat(Enumerable.Range(1, 6).SelectMany(i => new[] { $"image{i}Prompt", $"altText{i}" })), StringComparer.Ordinal);
    static readonly HashSet<string> Rules = new(StringComparer.Ordinal) { "malformed_json", "expected_object", "duplicate_field", "unknown_field", "missing_field", "expected_number", "expected_string", "expected_boolean", "expected_array", "unsupported_size", "length_limit", "must_be_empty", "unsupported_status", "required_nonblank", "duplicate_prompt", "forbidden_claim", "length_or_control", "title_suffix", "title_meaning", "required_disclaimer", "contact_data", "web_or_social", "validation_failed", "selected_size_mismatch", "required_label_missing", "content_missing", "score_range", "passed_failures_mismatch", "empty_bytes", "byte_limit", "unsupported_raster", "unsafe_svg", "source_format_mismatch", "dimensions", "design_too_small", "decode_failed", "decode_warning", "decoded_dimensions", "png_signature", "png_header", "unsafe_url", "non_public_address", "file_missing", "transport_error", "provider_timeout", "artifact_io", "authentication_failed", "upload_reservation_failed", "upload_failed", "upload_processing_failed", "generation_request_failed", "download_link_missing", "poll_failed", "poll_timeout", "invalid_reply_image_locator", "reply_image_not_owned", "reply_image_not_verified", "reply_image_missing", "reply_image_integrity", "reply_no_usable_source", "reply_sources_ambiguous", "reply_image_invalid_mime", "reply_image_size_mismatch", "reply_image_hash_mismatch", "reply_image_format_mismatch" };
    public static Entry Safe(Entry e) => new(Stages.Contains(e.Stage ?? "") ? e.Stage! : "redacted_stage",
        Outcomes.Contains(e.Outcome ?? "") ? e.Outcome! : "redacted_outcome", e.Slot is >= 1 and <= 6 ? e.Slot : null,
        e.Attempt is >= 1 and <= 3 ? e.Attempt : null, e.Score is >= 0 and <= 100 ? e.Score : null,
        e.Code == null ? null : Codes.Contains(e.Code) ? e.Code : "redacted_code",
        e.HttpStatus is >= 100 and <= 599 ? e.HttpStatus : null,
        e.Step == null ? null : Steps.Contains(e.Step) ? e.Step : "redacted_step",
        e.Field == null ? null : Fields.Contains(e.Field) ? e.Field : "redacted_field",
        e.Rule == null ? null : Rules.Contains(e.Rule) ? e.Rule : "redacted_rule",
        e.Line is >= 0 and <= 100000000 ? e.Line : null,
        e.BytePosition is >= 0 and <= 100000000 ? e.BytePosition : null,
        e.JobId is > 0 ? e.JobId : null,
        e.Rule == "forbidden_claim" ? MockupDiagnosticException.SafeTerm(e.MatchedTerm) : null,
        e.Stage == "description" && e.Code == "validation_exhausted" ? ListingValidation.SafeCodes(e.RuleCodes) : null,
        e.Stage == "description" && e.Code == "validation_exhausted" && e.InitialRuleCodes != null ? ListingValidation.SafeCodes(e.InitialRuleCodes) : null,
        e.Stage == "description" && e.Code == "validation_exhausted" ? ListingValidation.SafeFindings(e.RuleFindings) : null,
        e.Stage == "description" && e.Code == "validation_exhausted" ? ListingValidation.SafeFindings(e.InitialRuleFindings) : null,
        e.CorrelationIdPresent, e.ThreadIdPresent, e.ProviderMessageIdPresent,
        e.Count is >= 0 and <= 100000 ? e.Count : null,
        e.IdempotencyKey is { Length: > 0 and <= 80 } key && key.All(c => char.IsLetterOrDigit(c) || c is ':' or '-' or '_') ? key : null);
    static QuoteStatusChange Row(long id, QuoteStatus status, Entry e) => new() { QuoteRecordId = id,
        OldStatus = status, NewStatus = status, ChangedAt = DateTime.UtcNow, Actor = Actor,
        Notes = JsonSerializer.Serialize(Safe(e)) };
    public static void Add(QuoteRecord quote, string stage, string outcome) => Add(quote, stage, outcome, null);
    public static void Add(QuoteRecord quote, string stage, string outcome, string? code) => quote.History.Add(Row(quote.Id, quote.Status, new(stage, outcome, Code: code)));

    public static void Add(CrmDbContext db, long quoteId, string stage, string outcome, int? slot = null, int? attempt = null, int? score = null)
        => db.Add(Row(quoteId, QuoteStatus.CreatingMockup, new(stage, outcome, slot, attempt, score)));

    public static async Task AddTelemetryAsync(CrmDbContext db, long quoteId, string stage, string outcome,
        string code, CancellationToken ct, bool correlationIdPresent = false, bool threadIdPresent = false,
        bool providerMessageIdPresent = false, int count = 0, string? idempotencyKey = null)
    {
        var safeKey = idempotencyKey is { Length: > 0 and <= 80 } ? idempotencyKey : $"{stage}:{outcome}:{code}:{count}";
        if (await db.Set<QuoteStatusChange>().AnyAsync(x => x.QuoteRecordId == quoteId && x.Actor == Actor && x.Notes.Contains($"\"IdempotencyKey\":\"{safeKey}\""), ct)) return;
        db.Add(Row(quoteId, QuoteStatus.CreatingMockup, new(stage, outcome, Code: code,
            CorrelationIdPresent: correlationIdPresent, ThreadIdPresent: threadIdPresent,
            ProviderMessageIdPresent: providerMessageIdPresent, Count: count, IdempotencyKey: safeKey)));
    }
    public static Entry Failure(string previous, Exception error, int? image = null, string? step = null, int? attempt = null, long? jobId = null) => Safe(new(
        step is "description-request" or "description-policy" ? "description" : previous switch { "Pending" => "plan", "Ready" => "generation", "VerifyPending" => "verification",
            "ProductPublishPending" => "publication", _ => "creation" }, "failed", image, attempt,
        Code: previous == "Ready" ? QuoteMockupProcessor.GenerationFailureReason(error) : error switch
        {
            InvalidDataException { Message: "Invalid original customer email response." or "Missing or ambiguous original customer email response." } => "customer_email_missing_or_invalid",
            HttpRequestException { StatusCode: not null } => "http_error",
            HttpRequestException => "transport_error",
            OperationCanceledException => "provider_timeout",
            TimeoutException => "provider_timeout",
            MockupDiagnosticException or JsonException or InvalidDataException => "invalid_job_or_response",
            ArgumentException => "configuration_invalid",
            SourceConversionException => "source_conversion_failed",
            _ => "unexpected_failure_reconcile"
        }, HttpStatus: (error is MockupDiagnosticException ? error.InnerException : error) is HttpRequestException { StatusCode: { } status } ? (int)status : null,
        Step: error is MockupDiagnosticException d ? d.Step : step,
        Field: (error as MockupDiagnosticException)?.Field,
        Rule: error is MockupDiagnosticException diagnostic ? diagnostic.Rule : error is JsonException ? "malformed_json" : null,
        Line: error is MockupDiagnosticException detail ? detail.Line : (error as JsonException)?.LineNumber,
        BytePosition: error is MockupDiagnosticException position ? position.BytePosition : (error as JsonException)?.BytePositionInLine,
        JobId: jobId, MatchedTerm: (error as MockupDiagnosticException)?.MatchedTerm));
    public static void AddFailure(CrmDbContext db, long quoteId, Entry failure)
        => db.Add(Row(quoteId, QuoteStatus.CreatingMockup, failure));
    // Read only fixed codes/geometry from saved diagnostics, never provider or customer text.
    public static Entry? ReadFailure(string? document)
    {
        try
        {
            using var json = JsonDocument.Parse(document ?? "null");
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("failure", out var f) || f.ValueKind != JsonValueKind.Object) return null;
            if (!f.TryGetProperty("stage", out var stage) || stage.ValueKind != JsonValueKind.String ||
                !f.TryGetProperty("reason", out var reason) || reason.ValueKind != JsonValueKind.String) return null;
            int? image = f.TryGetProperty("image", out var slot) && slot.ValueKind == JsonValueKind.Number && slot.TryGetInt32(out var n) ? n : null;
            string[]? ReadCodes(string name) => f.TryGetProperty(name, out var codes) && codes.ValueKind == JsonValueKind.Array
                ? ListingValidation.SafeCodes(codes.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetString()! : "validation_failed")) : null;
            ListingFinding[]? ReadFindings(string name) => f.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array
                ? ListingValidation.SafeFindings(values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object && v.TryGetProperty("Code", out var c) && v.TryGetProperty("Term", out var t) && c.ValueKind == JsonValueKind.String && t.ValueKind == JsonValueKind.String).Select(v => new ListingFinding(v.GetProperty("Code").GetString()!, v.GetProperty("Term").GetString()!))) : null;
            return Safe(new(stage.GetString()!, reason.GetString() is "in_flight_reconcile" or "reply_no_usable_source" ? "review" : "failed", image, Code: reason.GetString(),
                RuleCodes: ReadCodes("ruleCodes"), InitialRuleCodes: ReadCodes("initialRuleCodes"), RuleFindings: ReadFindings("ruleFindings"), InitialRuleFindings: ReadFindings("initialRuleFindings")));
        }
        catch (JsonException) { return null; }
    }
    public static void AddError(CrmDbContext db, long quoteId, ShopifyGraphQL.Error e, int? attempt = null)
        => db.Add(Row(quoteId, QuoteStatus.CreatingMockup, new(e.Stage, "review", Attempt: attempt, Code: e.Code, HttpStatus: e.HttpStatus is { } s ? (int)s : null)));
    public static async Task WriteAsync(CrmDbContext db, long quoteId, string stage, string outcome, CancellationToken ct, int? slot = null, int? attempt = null)
    {
        Add(db, quoteId, stage, outcome, slot, attempt);
        await db.SaveChangesAsync(ct);
    }

    public static Entry? Read(QuoteStatusChange row)
    {
        if (row.Actor != Actor || row.Notes is not { Length: <= 2000 }) return null;
        try { var e = JsonSerializer.Deserialize<Entry>(row.Notes); return e == null ? null : Safe(e); }
        catch (JsonException) { return null; }
    }
    // Never let logging/storage exceptions be mistaken for handled Shopify pre-create failures.
    internal sealed class PersistenceFailure(Exception inner) : Exception("Timeline persistence failed; outcome requires reconciliation.", inner);
    public static async Task ReportAsync(Func<Signal, Task>? progress, string stage, string outcome, int? slot = null)
    {
        if (progress == null) return;
        try { await progress(new(stage, outcome, slot)); }
        catch (Exception e) { throw new PersistenceFailure(e); }
    }
}
