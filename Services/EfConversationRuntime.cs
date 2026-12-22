using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed class EfConversationStore(CrmDbContext db) : IConversationStore
{
    // No schema change: new reply work uses a sentinel, never ingest time, when provider chronology is missing.
    internal static readonly DateTime UnverifiedReplyTime = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);

    public Task<bool> ContainsMessageAsync(string id, CancellationToken ct) => db.ZohoConversationMessages.AnyAsync(x => x.ZohoMessageId == id, ct);
    public async Task<InboundDuplicateOutcome> ReconcileInboundAsync(ZohoInboundEnvelope x, CancellationToken ct)
    {
        var found = await db.ZohoConversationMessages.SingleOrDefaultAsync(m => m.ZohoMessageId == x.MessageId, ct);
        if (found is null) return InboundDuplicateOutcome.Duplicate;
        var resolution = await FindConversationAsync(x, ct);
        if (resolution.IsAmbiguous || resolution.Conversation is null || resolution.Conversation.Id == found.ConversationId)
        {
            if (resolution.Conversation?.QuoteRecordId is long duplicateQuote)
                await RecordTelemetryAsync(duplicateQuote, "inbound-poll", "skipped", "duplicate", !string.IsNullOrWhiteSpace(resolution.Conversation.ThreadId), 1, ct);
            return InboundDuplicateOutcome.Duplicate;
        }
        var target = resolution.Conversation;
        found.ConversationId = target.Id;
        found.Conversation = target;
        await db.SaveChangesAsync(ct);
        if (target.QuoteRecordId is long quoteId)
            await RecordTelemetryAsync(quoteId, "inbound-poll", "succeeded", "reconciled", !string.IsNullOrWhiteSpace(target.ThreadId), 1, ct);
        return InboundDuplicateOutcome.Reconciled;
    }
    public async Task<ZohoConversationMessage> PersistInboundAsync(ZohoInboundEnvelope x, CancellationToken ct)
    {
        var found = await db.ZohoConversationMessages.SingleOrDefaultAsync(m => m.ZohoMessageId == x.MessageId, ct);
        if (found != null) return found;
        // Match existing thread by reply headers first; token only fallback. Never create one thread per header value.
        ZohoConversation? conversation = (await FindConversationAsync(x, ct)).Conversation;
        if (conversation is null)
        {
            conversation = new ZohoConversation { ThreadId = x.Token ?? "zoho-" + Guid.NewGuid().ToString("N") };
            db.ZohoConversations.Add(conversation);
        }
        var message = new ZohoConversationMessage { ZohoMessageId = x.MessageId, FolderId = x.FolderId ?? "", InReplyTo = x.InReplyTo, References = x.References, ConversationToken = x.Token, Subject = x.Subject, Sender = x.Sender, ProviderStatus2 = x.Status2, IsProviderReply = true, Body = x.Body, IsInbound = true, ReceivedAt = x.ProviderReceivedAt ?? (x.ReplyAnalysisPending ? UnverifiedReplyTime : DateTime.UtcNow), Conversation = conversation };
        if (x.ReplyAnalysisPending) message.State = InboundMessageState.ReplyAnalysisPending;
        db.ZohoConversationMessages.Add(message);
        await db.SaveChangesAsync(ct);
        if (conversation.QuoteRecordId is long quoteId)
        {
            await JobTimeline.AddTelemetryAsync(db, quoteId, "inbound-poll", "succeeded", "poll_complete", ct,
                correlationIdPresent: true, threadIdPresent: !string.IsNullOrWhiteSpace(conversation.ThreadId), count: 1,
                idempotencyKey: $"inbound-poll:{quoteId}:{message.ZohoMessageId}");
            await JobTimeline.AddTelemetryAsync(db, quoteId, "conversation-match", "succeeded", "thread_match", ct,
                correlationIdPresent: true, threadIdPresent: !string.IsNullOrWhiteSpace(conversation.ThreadId), count: 1,
                idempotencyKey: $"conversation-match:{quoteId}:{message.ZohoMessageId}");
            await db.SaveChangesAsync(ct);
        }
        return message;
    }
    public async Task<IReadOnlyList<ZohoConversationMessage>> GetThreadAsync(ZohoConversationMessage message, CancellationToken ct) => await db.ZohoConversationMessages.AsNoTracking().Where(x => x.ConversationId == message.ConversationId).Include(x => x.Conversation).Include(x => x.Attachments).OrderBy(x => x.ReceivedAt).ToListAsync(ct);
    public async Task SaveAnalysisAsync(ZohoConversationMessage message, AiDecision d, CancellationToken ct)
    {
        var analysis = await db.AiAnalyses.SingleOrDefaultAsync(x => x.MessageId == message.Id, ct);
        if (analysis is null)
        {
            analysis = new AiAnalysis { MessageId = message.Id };
            db.AiAnalyses.Add(analysis);
        }

        analysis.AnalyzedContent = Bound(message.Body);
        analysis.Intent = d.Intent;
        analysis.Confidence = d.Confidence;
        analysis.CustomerRequest = Bound(d.CustomerRequest);
        analysis.RequestedChanges = Bound(d.RequestedChanges);
        analysis.ImageReferences = Bound(d.ImageReferences);
        analysis.NeedsHumanReview = d.NeedsHumanReview;
        analysis.Reason = Bound(d.Reason);
        message.Analysis = analysis;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another worker may have won the unique MessageId insert. Reuse its row;
            // unrelated persistence errors still surface unchanged.
            db.Entry(analysis).State = EntityState.Detached;
            var existing = await db.AiAnalyses.SingleOrDefaultAsync(x => x.MessageId == message.Id, ct);
            if (existing is null) throw;
            ApplyAnalysis(existing, message, d);
            message.Analysis = existing;
            await db.SaveChangesAsync(ct);
        }
    }

    private static void ApplyAnalysis(AiAnalysis analysis, ZohoConversationMessage message, AiDecision d)
    {
        analysis.AnalyzedContent = Bound(message.Body);
        analysis.Intent = d.Intent;
        analysis.Confidence = d.Confidence;
        analysis.CustomerRequest = Bound(d.CustomerRequest);
        analysis.RequestedChanges = Bound(d.RequestedChanges);
        analysis.ImageReferences = Bound(d.ImageReferences);
        analysis.NeedsHumanReview = d.NeedsHumanReview;
        analysis.Reason = Bound(d.Reason);
    }
    public async Task MarkStateAsync(ZohoConversationMessage message, ConversationState state, CancellationToken ct)
    {
        message.Conversation.State = state;
        message.State = state == ConversationState.Failed ? InboundMessageState.Failed : InboundMessageState.Processed;
        var conversationEntry = db.Entry(message.Conversation);
        conversationEntry.State = EntityState.Modified;
        conversationEntry.Property(x => x.State).IsModified = true;
        conversationEntry.Property(x => x.ReminderOptOut).IsModified = true;
        db.Entry(message).State = EntityState.Modified;
        await db.SaveChangesAsync(ct);
    }
    public async Task<bool> TryClaimConversationAsync(long conversationId, long expectedVersion, CancellationToken ct)
    {
        var changed = await db.ZohoConversations.Where(x => x.Id == conversationId && x.Version == expectedVersion && x.State != ConversationState.Closed && x.State != ConversationState.Approved)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, x => x.Version + 1).SetProperty(x => x.UpdatedAt, _ => DateTime.UtcNow), ct);
        return changed == 1;
    }
    public async Task SaveAttachmentAsync(ZohoAttachment attachment, CancellationToken ct)
    {
        if (attachment.MessageId <= 0 || string.IsNullOrWhiteSpace(attachment.StoredPath)) throw new InvalidDataException("attachment_not_persistable");
        db.ZohoAttachments.Add(attachment);
        await db.SaveChangesAsync(ct);
    }
    public async Task SaveReplyImagesAsync(ZohoConversationMessage message, string folderId, IReadOnlyList<ZohoReplyImagePayload> images, CancellationToken ct)
    {
        foreach (var image in images.Where(x => x.Content is { Length: > 0 } && (!string.IsNullOrWhiteSpace(x.Id) || !string.IsNullOrWhiteSpace(x.ContentId))))
        {
            var row = new ZohoReplyImageRecord { MessageId = message.Id, ZohoMessageId = message.ZohoMessageId, FolderId = folderId, Kind = image.Kind, AttachmentId = image.Id, ContentId = image.ContentId, FileName = Path.GetFileName(image.FileName.Replace('\\', '/')), ContentType = ReplyDbImage.NormalizeRasterMime(image.ContentType, SourceConverter.Sniff(image.Content, null)), Content = image.Content, Size = image.Content.LongLength, Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.Content)).ToLowerInvariant() };
            if (!await db.ZohoReplyImages.AnyAsync(x => x.ZohoMessageId == row.ZohoMessageId && x.Kind == row.Kind && x.AttachmentId == row.AttachmentId && x.ContentId == row.ContentId, ct)) db.ZohoReplyImages.Add(row);
        }
        await db.SaveChangesAsync(ct);
    }
    public async Task SaveRevisionAsync(MockupRevision revision, CancellationToken ct)
    {
        db.MockupRevisions.Add(revision);
        await db.SaveChangesAsync(ct);
    }
    public async Task<QuoteRecord?> CreateRequoteAsync(ZohoConversationMessage message, AiDecision decision, IReadOnlyList<ZohoAttachment> images, CancellationToken ct)
    {
        var key = LegacyRequoteKey(message);
        var existing = await db.Quotes.SingleOrDefaultAsync(x => x.RequoteIdempotencyKey == key, ct);
        if (existing is not null) return existing;
        var payload = System.Text.Json.JsonSerializer.Serialize(new { sourceConversationId = message.ConversationId, sourceMessageId = message.ZohoMessageId, customerRequest = Bound(decision.CustomerRequest), requestedChanges = Bound(decision.RequestedChanges), decision = "CREATE_MOCKUP", reason = Bound(decision.Reason), attachments = images.Take(5).Select(x => new { x.FileName, x.ContentType, x.Size, x.Sha256, x.StoredPath }).ToArray() });
        var now = DateTime.UtcNow;
        var quote = new QuoteRecord { ExternalId = 0, Object = "requote", Type = "custom_design", SubmissionNumber = 0, CustomiserId = 0, FormId = 0, Status = QuoteStatus.NewlySynced, RawPayload = payload, RequoteIdempotencyKey = key, CreatedAt = now, FirstSyncedAt = now, LastSyncedAt = now };
        db.Quotes.Add(quote);
        try { await db.SaveChangesAsync(ct); return quote; }
        catch (DbUpdateException) { db.Entry(quote).State = EntityState.Detached; return await db.Quotes.SingleOrDefaultAsync(x => x.RequoteIdempotencyKey == key, ct); }
    }
    internal static string LegacyRequoteKey(ZohoConversationMessage message) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{message.ConversationId}:{message.ZohoMessageId}:CREATE_MOCKUP"))).ToLowerInvariant();
    public Task<MockupRevision?> FindRevisionAsync(long conversationId, long sourceMessageId, string promptHash, CancellationToken ct)
        => db.MockupRevisions.SingleOrDefaultAsync(x => x.ConversationId == conversationId && x.SourceMessageId == sourceMessageId && x.PromptHash == promptHash, ct);
    public async Task RecordTelemetryAsync(long quoteId, string stage, string outcome, string code, bool threadIdPresent, int count, CancellationToken ct)
    {
        await JobTimeline.AddTelemetryAsync(db, quoteId, stage, outcome, code, ct, correlationIdPresent: true, threadIdPresent: threadIdPresent, count: count, idempotencyKey: $"{stage}:{outcome}:{code}:{quoteId}:{count}");
        await db.SaveChangesAsync(ct);
    }
    private static string? NormalizeMessageId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var id = value.Trim();
        return id.Length >= 2 && id[0] == '<' && id[^1] == '>' ? id[1..^1] : id;
    }

    private sealed record ConversationResolution(ZohoConversation? Conversation, bool IsAmbiguous);

    private async Task<ConversationResolution> FindConversationAsync(ZohoInboundEnvelope x, CancellationToken ct)
    {
        var ids = new List<string>();
        if (NormalizeMessageId(x.InReplyTo) is { } reply) ids.Add(reply);
        if (!string.IsNullOrWhiteSpace(x.References)) ids.AddRange(x.References.Split([' ', ',', '<', '>'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(NormalizeMessageId).OfType<string>());
        if (ids.Count > 0)
        {
            var matches = await db.ZohoConversationMessages.Where(m => ids.Contains(m.ZohoMessageId)).Select(m => m.Conversation).Distinct().ToListAsync(ct);
            if (matches.Count == 1) return new(matches[0], false);
            if (matches.Count > 1) return new(null, true);
        }
        if (string.IsNullOrWhiteSpace(x.Token)) return new(null, false);
        var token = x.Token.Trim();
        var unprefixed = token.StartsWith("zoho-", StringComparison.OrdinalIgnoreCase) ? token[5..] : token;
        var prefixed = "zoho-" + unprefixed;
        var tokenMatches = await db.ZohoConversations.Where(c => c.ThreadId == token || c.ThreadId == prefixed).ToListAsync(ct);
        return tokenMatches.Count == 1 ? new(tokenMatches[0], false) : new(null, tokenMatches.Count > 1);
    }

    private static string Bound(string value) => value.Length <= 4096 ? value : value[..4096];
}


