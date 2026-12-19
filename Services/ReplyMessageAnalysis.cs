using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed class ReplyMessageAnalysis(IDbContextFactory<CrmDbContext> factory, IZohoReadClient mail, ZohoMailOptions options, IConversationAi ai)
{
    private const int MaxStoredBody = 262_144;
    private const int MaxAiBody = 3_900; // Leave room for the exact MessageId and turn metadata in the 4096-character AI turn.

    private const InboundMessageState Pending = InboundMessageState.ReplyAnalysisPending;
    private const InboundMessageState Completed = InboundMessageState.ReplyAnalysisCompleted;
    private const RegexOptions TextOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex SizeCue = new(@"\b(?:(?:sign|logo|mockup|board)\s+(?:size|width|height|length)|(?:size|width|height|length)\s+of\s+(?:the\s+)?(?:sign|logo|board)|(?:kích\s+thước|chiều\s+rộng|chiều\s+cao)\s+(?:biển|bảng|logo))\b", TextOptions);
    private static readonly Regex Dimension = new(@"\b(?<amount>[0-9]+(?:[.,][0-9]+)?)\s*-?\s*(?<unit>in\b|inch(?:es)?\b|cm\b|[""”″])", TextOptions);
    private static readonly Regex Number = new(@"[0-9]+(?:[.,][0-9]+)?", TextOptions);
    private static readonly Regex UncertainWidth = new(@"\b(?:not|never|no|don['’]t|instead of|or|between|around|about|roughly|approx\w*|at least|at most|minimum|maximum|more than|less than|height|tall|high|cao|không)\b|[-−~<>±/]\s*[0-9]", TextOptions);
    private static readonly Regex FormSizeLabel = new(@"\b(?:size|width|length|kích thước)\b", TextOptions);
    private static readonly Regex NotesLabel = new(@"\b(?:notes?|message|comments?|instructions?|tell us|about your sign|describe|details|ghi chú|yêu cầu|lời nhắn)\b", TextOptions);

    public sealed record Accepted(long Id, bool Inserted, bool Pending);

    public async Task<List<long>> PendingIdsAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // Prioritize never-attempted work, then rotate retry rows by their last recorded attempt.
        return await db.ZohoConversationMessages.AsNoTracking().Where(m => m.State == Pending)
            .OrderBy(m => m.Analysis != null).ThenBy(m => m.Analysis!.CreatedAt).ThenBy(m => m.Id)
            .Select(m => m.Id).Take(100).ToListAsync(ct);
    }

    // null is a historical duplicate: preserve legacy image backfill without enrolling it.
    public async Task<Accepted?> AcceptAsync(ZohoInboundEnvelope inbound, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var existing = await FindAsync(db, inbound.MessageId, ct);
        if (existing is not null) return Known(existing);
        try
        {
            var persisted = await new EfConversationStore(db).PersistInboundAsync(inbound with
            {
                Body = "", ReplyAnalysisPending = true
            }, ct);
            return Known(persisted, inserted: true);
        }
        catch (DbUpdateException ex) when (UniqueConflict(ex))
        {
            db.ChangeTracker.Clear();
            existing = await FindAsync(db, inbound.MessageId, ct);
            if (existing is null) throw; // Other unique conflicts retry on a later poll; no poisoned context survives.
            return Known(existing);
        }
    }

    private static Accepted? Known(ZohoConversationMessage message, bool inserted = false) => message.State switch
    {
        Pending => new(message.Id, inserted, true),
        Completed => new(message.Id, false, false),
        _ => null
    };

    private static Task<ZohoConversationMessage?> FindAsync(CrmDbContext db, string providerId, CancellationToken ct) =>
        db.ZohoConversationMessages.AsNoTracking().SingleOrDefaultAsync(x => x.ZohoMessageId == providerId, ct);

    public async Task<bool> AnalyzeAsync(long messageId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var target = await db.ZohoConversationMessages.AsNoTracking().Include(x => x.Conversation).SingleOrDefaultAsync(x => x.Id == messageId && x.IsInbound && x.State == Pending, ct);
        if (target is null) return true;
        var folderId = target.FolderId ?? "";
        if (!long.TryParse(folderId, NumberStyles.None, CultureInfo.InvariantCulture, out var folder) || folder <= 0)
            return await FinishAsync(target, Keep("reply_folder_unverified", review: true), ct);
        if (target.ReceivedAt <= DateTime.UnixEpoch || target.ReceivedAt > DateTime.UtcNow)
            return await FinishAsync(target, Keep("reply_time_unverified", review: true), ct);
        if (target.Body.Length == 0)
        {
            var body = await FullBodyAsync(folderId, target.ZohoMessageId, ct);
            if (body is null) return await FinishAsync(target, Keep("content_unavailable", retry: true), ct);
            // Do not overwrite a body/decision saved by another attempt.
            if (db.Database.IsRelational())
                await db.ZohoConversationMessages.Where(x => x.Id == messageId && x.State == Pending && x.Body == "")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Body, body), ct);
            else
            {
                var row = await db.ZohoConversationMessages.FindAsync([messageId], ct);
                if (row is { State: Pending, Body.Length: 0 }) { row.Body = body; await db.SaveChangesAsync(ct); }
            }
            target = await db.ZohoConversationMessages.AsNoTracking().Include(x => x.Conversation).SingleAsync(x => x.Id == messageId, ct);
            if (target.State != Pending) return true;
        }
        if (target.Conversation.QuoteRecordId is not long quoteId)
            return await FinishAsync(target, Keep("quote_required", review: true), ct);
        var latest = ReplyContentExtractor.ExtractLatestReply(target.Body);
        if (!latest.IsVerified)
            return await FinishAsync(target, Keep("reply_body_not_verified", review: true), ct);
        if (latest.Text.Length > MaxAiBody || string.IsNullOrWhiteSpace(latest.Text))
            return await FinishAsync(target, Keep("reply_body_not_analyzable", review: true), ct);
        // Pass the verified full body so the provider client can distinguish quoted-only CIDs.
        var images = await mail.GetVerifiedReplyImagesAsync(options.AccountId, folderId, target.ZohoMessageId, target.Body, ct);
        if (images.FailureCode != null || images.Images.Any(x => x.FailureCode != null || x.Content.Length == 0))
            return await FinishAsync(target, Keep("reply_images_unavailable", retry: true), ct);
        if (images.Images.Count > 0)
            await new EfConversationStore(db).SaveReplyImagesAsync(target, folderId, images.Images, ct);
        // Older attempts may have persisted quoted inline images. Only reference the
        // identities verified and returned for this latest-reply extraction.
        // Metadata-only inline candidates are retained for audit by the verified reader,
        // but are not proven to belong to the current text. Do not use them as visual references.
        var currentImages = ReplyMockupPolicy.SelectReferenceImages(latest, images.Images);
        var imageKeys = currentImages.Select(i => (i.Kind, i.Id, i.ContentId)).ToHashSet();
        var storedImages = await db.ZohoReplyImages.AsNoTracking().Where(i => i.MessageId == messageId).OrderBy(i => i.Id)
            .Select(i => new { i.Id, i.Kind, i.AttachmentId, i.ContentId, i.Size, i.Sha256 }).ToListAsync(ct);
        // Only persist references whose stored bytes match the latest verified download.
        // Attachments inform downstream mockup work, not the intent decision.
        var references = storedImages.Where(row => imageKeys.Contains((row.Kind, row.AttachmentId, row.ContentId)) &&
            currentImages.Any(i => (i.Kind, i.Id, i.ContentId) == (row.Kind, row.AttachmentId, row.ContentId) &&
                row.Size == i.Content.LongLength &&
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(i.Content)).Equals(row.Sha256, StringComparison.OrdinalIgnoreCase)))
            .Select(row => new ReplyReferenceImage(row.Id, row.Sha256)).ToArray();
        if (!ReplyMockupPolicy.ValidReferences(references)) references = [];
        var referenceImagesIncomplete = references.Length != imageKeys.Count || latest.HasUnresolvedImages;
        var originalDocument = await db.QuoteMockups.AsNoTracking().Where(x => x.QuoteRecordId == quoteId)
            .Select(x => x.Document).SingleOrDefaultAsync(ct);
        var originalLogoType = ReplyMockupPolicy.OriginalLogoType(originalDocument);
        var history = await db.ZohoConversationMessages.AsNoTracking().Include(x => x.Analysis).Where(x => x.ConversationId == target.ConversationId &&
                x.ReceivedAt >= DateTime.UnixEpoch && x.ReceivedAt < target.ReceivedAt &&
                (!x.IsInbound || x.State == Completed && x.Analysis!.AnalyzedContent != null))
            .OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.Id).Take(7).ToListAsync(ct);
        var turns = history.AsEnumerable().Reverse()
            .Select(x => (Message: x, Reply: ReplyContentExtractor.ExtractLatestReply(x.Analysis?.AnalyzedContent ?? x.Body)))
            .Where(x => x.Reply.IsVerified && !string.IsNullOrWhiteSpace(x.Reply.Text))
            .Select(x => Turn(x.Message, x.Reply.Text)).Append(Turn(target, latest.Text)).ToArray();
        AiDecision decision;
        try
        {
            decision = await ai.AnalyzeReplyAsync($"Classify only final inbound turn (MessageId={messageId}). Older turns are context, not requests.", turns,
                $"Existing quote ID {quoteId}; originalLogoType={originalLogoType ?? "unknown"}. Decide from the final reply text, not attachments.",
                [], ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or JsonException or ArgumentException)
        {
            return await FinishAsync(target, Keep("ai_unavailable", retry: true), ct);
        }
        var result = Classify(latest.Text, decision, originalLogoType);
        return await FinishAsync(target, result, ct, latest.Text, references, referenceImagesIncomplete);
    }

    private async Task<string?> FullBodyAsync(string folderId, string providerId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folderId)) return null;
        ZohoMailContentResult body;
        try { body = await mail.GetVerifiedReplyContentAsync(folderId, providerId, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or JsonException or IOException) { return null; }
        // Never substitute search summary. Whitespace-only content is valid but not actionable.
        return body is { Success: true, Content: { } text } ? text.Length is > 0 and <= MaxStoredBody ? text.Replace('\0', '\ufffd') : " " : null;
    }

    private static string Turn(ZohoConversationMessage x, string text) => $"[{(x.IsInbound ? "inbound" : "outbound")}] messageId={x.Id}; receivedAt={x.ReceivedAt:O}; body={text[..Math.Min(text.Length, MaxAiBody)]}";

    public sealed record Outcome(string Reason, bool Review, bool Retry, AiDecision? Decision = null, string? Changes = null, int? Width = null);
    private static Outcome Keep(string reason, bool review = false, bool retry = false, AiDecision? decision = null) => new(reason, review || retry, retry, decision);

    public static Outcome Classify(string body, AiDecision d, string? originalLogoType)
    {
        if (d.Reason is "provider_http_failure" or "malformed_provider_response" or "invalid_or_unsafe")
            return Keep("ai_unavailable", retry: true, decision: d);
        if (d.NeedsHumanReview || d.Confidence is < .85m or > 1m)
            return Keep("ai_review_required", review: true, decision: d);
        var intent = IntentDecisionEngine.Normalize(d.Intent);
        var classification = IntentDecisionEngine.Decide(intent, true);
        if (!classification.CreateMockup && intent != "SIZE_CHANGE") return Keep(classification.Reason, intent is "UNCLEAR" or "DESIGN_CLARIFICATION", decision: d);
        if (string.IsNullOrWhiteSpace(d.RequestedChanges) || d.RequestedChanges.Length > MaxAiBody || d.RequestedChanges.Contains('\0'))
            return Keep("invalid_design_changes", review: true, decision: d);
        // Only an explicit text-classified logo replacement requires replacement review.
        // Attachment presence or AI-supplied image references never decides the intent.
        if (intent == "LOGO_CHANGE")
            return Keep("replacement_artwork_review", review: true, decision: d);
        var fontChange = ReplyMockupPolicy.HasFontChange(body) || ReplyMockupPolicy.HasFontChange(d.RequestedChanges);
        if (fontChange && originalLogoType != "text")
            return Keep("reply_font_requires_text_logo", review: true, decision: d);
        var text = body;
        int? width = null;
        if (intent == "SIZE_CHANGE" || SizeCue.IsMatch(text) || SizeCue.IsMatch(d.RequestedChanges) ||
            !fontChange && (Dimension.IsMatch(text) || Dimension.IsMatch(d.RequestedChanges)))
        {
            var sourceWidth = ExplicitWidth(text);
            var reportedWidth = ExplicitWidth(d.RequestedChanges);
            if (sourceWidth is null || sourceWidth != reportedWidth)
                return Keep("reply_size_unresolved", review: true, decision: d);
            if (sourceWidth.Value != decimal.Truncate(sourceWidth.Value) || sourceWidth.Value is < 1 or > int.MaxValue ||
                !ProductPricingPolicy.GetSupportedSizes(originalLogoType).Contains((int)sourceWidth.Value)) return Keep("reply_size_unresolved", review: true, decision: d);
            width = (int)sourceWidth.Value;
        }
        return new(classification.Reason, false, false, d, d.RequestedChanges.Trim(), width);
    }

    private static decimal? ExplicitWidth(string text)
    {
        var dimensions = Dimension.Matches(text);
        // One unambiguous width only. Do not turn ranges, alternatives, heights or multi-axis dimensions into a quote.
        if (dimensions.Count != 1 || Number.Matches(text).Count != 1 || UncertainWidth.IsMatch(text) ||
            !decimal.TryParse(dimensions[0].Groups["amount"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)) return null;
        return dimensions[0].Groups["unit"].Value.Equals("cm", StringComparison.OrdinalIgnoreCase) ? amount / 2.54m : amount;
    }

    private async Task<bool> FinishAsync(ZohoConversationMessage target, Outcome result, CancellationToken ct, string? analyzedContent = null, ReplyReferenceImage[]? references = null, bool referenceImagesIncomplete = false)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // Serialize decision writers by persisted MessageId, without holding a lock across provider calls.
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var message = db.Database.IsRelational()
            ? await db.ZohoConversationMessages.FromSqlInterpolated($"SELECT * FROM \"ZohoConversationMessages\" WHERE \"Id\" = {target.Id} FOR UPDATE").SingleAsync(ct)
            : await db.ZohoConversationMessages.SingleAsync(x => x.Id == target.Id, ct);
        if (message.State != Pending) return true;
        if (message.Body != target.Body || message.ConversationId != target.ConversationId) return false;

        var key = QuoteRecord.ReplyRequoteKeyPrefix + message.Id.ToString(CultureInfo.InvariantCulture);
        var analysis = await db.AiAnalyses.SingleOrDefaultAsync(x => x.MessageId == message.Id, ct);
        if (result.Changes is { } changes)
        {
            var oldKey = EfConversationStore.LegacyRequoteKey(message);
            if (await db.Quotes.AnyAsync(q => q.RequoteIdempotencyKey == oldKey || q.RequoteIdempotencyKey == key, ct) ||
                db.Database.IsNpgsql() && await HasLegacyProviderRequoteAsync(db, message.ZohoMessageId, ct) ||
                await db.MockupRevisions.AnyAsync(r => r.SourceMessageId == message.Id, ct))
                result = Keep("requote_already_exists", decision: result.Decision);
            else if (await BuildQuoteAsync(db, message, target.Conversation.QuoteRecordId, key, changes, result.Width, analyzedContent ?? "", references ?? [], referenceImagesIncomplete, ct) is { } quote)
                db.Quotes.Add(quote);
            else
                result = Keep("supported_source_required", review: true, decision: result.Decision);
        }
        if (analysis is null) db.AiAnalyses.Add(analysis = new AiAnalysis { MessageId = message.Id });
        analysis.Intent = result.Changes is not null ? "CREATE_MOCKUP" : "KEEP_UNCHANGED";
        analysis.Reason = result.Reason;
        analysis.NeedsHumanReview = result.Review;
        analysis.Confidence = Math.Clamp(result.Decision?.Confidence ?? 0m, 0m, 1m);
        analysis.CustomerRequest = Bound(result.Decision?.CustomerRequest);
        analysis.RequestedChanges = Bound(result.Decision?.RequestedChanges);
        analysis.ImageReferences = JsonSerializer.Serialize((references ?? []).Select(i => i.Id.ToString(CultureInfo.InvariantCulture)).ToArray()); // Never AI paths/URLs.
        analysis.AnalyzedContent = result.Decision is not null ? analyzedContent : null;
        analysis.CreatedAt = DateTime.UtcNow;
        if (!result.Retry) message.State = Completed;
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return !result.Retry;
    }

    private static Task<bool> HasLegacyProviderRequoteAsync(CrmDbContext db, string providerId, CancellationToken ct)
    {
        var source = JsonSerializer.Serialize(new { sourceMessageId = providerId });
        return db.Quotes.AnyAsync(q => q.ExternalId == 0 && q.Object == "requote" && EF.Functions.JsonContains(q.RawPayload, source), ct);
    }

    private static async Task<QuoteRecord?> BuildQuoteAsync(CrmDbContext db, ZohoConversationMessage message, long? analyzedQuoteId, string key, string changes, int? requestedWidth, string replyText, ReplyReferenceImage[] references, bool referenceImagesIncomplete, CancellationToken ct)
    {
        var quoteId = await db.ZohoConversations.Where(x => x.Id == message.ConversationId).Select(x => x.QuoteRecordId).SingleAsync(ct);
        if (quoteId is null || quoteId != analyzedQuoteId) return null;
        var original = await db.Quotes.AsNoTracking().Include(x => x.Files).Include(x => x.Responses).Include(x => x.Mockup).SingleOrDefaultAsync(x => x.Id == quoteId, ct);
        if (original is null || original.ExternalId <= 0) return null;
        var sources = original.Files.Where(MockupPolicy.ImageCandidate).ToArray();
        // Current processor uses one raster; multiple candidates cannot prove which artwork to retain.
        if (sources.Length != 1 || !MockupPolicy.Eligible(sources[0]) || new Uri(sources[0].Url!).Port != 443) return null;
        var source = sources[0];
        var logoType = ReplyMockupPolicy.OriginalLogoType(original.Mockup?.Document);
        if ((ReplyMockupPolicy.HasFontChange(replyText) || ReplyMockupPolicy.HasFontChange(changes)) && logoType != "text") return null;
        if (!ReplyMockupPolicy.ValidReferences(references)) return null;
        var width = requestedWidth ?? ReplyMockupPolicy.OriginalSelectedSize(original.Mockup?.Document, logoType)
            ?? OriginalWidth(original.Responses, logoType);
        var now = DateTime.UtcNow;
        return new QuoteRecord
        {
            ExternalId = 0, Object = "requote", Type = "custom_design", SubmissionNumber = 0, CustomiserId = 0, FormId = 0,
            Status = QuoteStatus.NewlySynced, CreatedAt = now, FirstSyncedAt = now, LastSyncedAt = now, RequoteIdempotencyKey = key,
            RawPayload = JsonSerializer.Serialize(new { Source = "ZohoReply", MessageId = message.Id, OriginalQuoteId = original.Id,
                RequestedChanges = changes, WidthInches = width, ReferenceImages = references, ReferenceImagesIncomplete = referenceImagesIncomplete, Inputs = new[] { new { QuoteFileId = source.Id, source.Position } } }),
            Files = [new QuoteFileRecord { Kind = source.Kind, OriginalFilename = source.OriginalFilename, Url = source.Url }],
            Responses = [new QuoteResponseRecord { Label = "Design change notes", Value = JsonSerializer.Serialize(changes) },
                new QuoteResponseRecord { Position = 1, Label = "Preferred width", Value = JsonSerializer.Serialize($"{width} in") }]
        };
    }

    private static int OriginalWidth(List<QuoteResponseRecord> responses, string? logoType)
    {
        // Match existing form precedence without running or changing the consumer.
        var values = responses.OrderBy(x => x.Position).ThenBy(x => x.Id)
            .Select(x => (Label: x.Label ?? "", Text: ResponseText(x.Value))).ToArray();
        var form = values.Where(x => FormSizeLabel.IsMatch(x.Label)).Select(x => x.Text).FirstOrDefault(x => MockupPolicy.ParseSize(x) != null);
        var notes = string.Join('\n', values.Where(x => !FormSizeLabel.IsMatch(x.Label) && NotesLabel.IsMatch(x.Label)).Select(x => x.Text));
        var requested = MockupPolicy.ParseRequestedSize(form) ?? MockupPolicy.ParseRequestedSize(notes) ?? MockupPolicy.DefaultSize;
        return ProductPricingPolicy.GetNearestSize(logoType, requested);
    }

    private static string? ResponseText(string value)
    {
        try { return JsonSerializer.Deserialize<JsonElement>(value) is { ValueKind: JsonValueKind.String } e ? e.GetString() : null; }
        catch (JsonException) { return null; }
    }

    private static bool UniqueConflict(DbUpdateException e) => e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
    private static string Bound(string? value) => (value ?? "")[..Math.Min(value?.Length ?? 0, 4096)].Replace('\0', '\ufffd');
}
