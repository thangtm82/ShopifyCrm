using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed class ZohoReplyDelivery(CrmDbContext db, IZohoReadClient zoho, ILogger<ZohoReplyDelivery>? log = null)
{
    public async Task<DeliveryState> SendAsync(ReplyDelivery delivery, CancellationToken ct)
    {
        var correlationId = "delivery-" + delivery.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ProductionFlowTelemetry.Write(log ?? NullLogger<ZohoReplyDelivery>.Instance, "thread-reply", "started", correlationId, "reply");
        if (delivery.State == DeliveryState.Sent) return delivery.State;
        delivery.State = DeliveryState.Sending;
        delivery.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        try
        {
            var result = await zoho.ReplyAsync(delivery.ParentZohoMessageId, delivery.Subject, delivery.Body, ct);
            delivery.State = result.Success ? DeliveryState.Sent : DeliveryState.Failed;
            ProductionFlowTelemetry.Write(log ?? NullLogger<ZohoReplyDelivery>.Instance, "thread-reply", result.Success ? "succeeded" : "failed", correlationId, result.Success ? "provider_confirmed" : "provider_failure", state: delivery.State.ToString(), providerMessageIdPresent: result.MessageId is not null, threadIdPresent: !string.IsNullOrWhiteSpace(delivery.ParentZohoMessageId));
        }
        catch (HttpRequestException ex) { (log ?? NullLogger<ZohoReplyDelivery>.Instance).LogError(ex, "Zoho reply delivery transport failure. {CorrelationId}", correlationId); delivery.State = DeliveryState.Uncertain; ProductionFlowTelemetry.Write(log ?? NullLogger<ZohoReplyDelivery>.Instance, "thread-reply", "uncertain", correlationId, "transport_failure", state: delivery.State.ToString(), threadIdPresent: !string.IsNullOrWhiteSpace(delivery.ParentZohoMessageId)); }
        delivery.UpdatedAt = DateTime.UtcNow;
        if (delivery.ConversationId > 0)
        {
            var quoteId = await db.ZohoConversations.Where(x => x.Id == delivery.ConversationId).Select(x => x.QuoteRecordId).SingleOrDefaultAsync(ct);
            if (quoteId is long id)
            {
                await JobTimeline.AddTelemetryAsync(db, id, "thread-reply", delivery.State == DeliveryState.Sent ? "succeeded" : delivery.State == DeliveryState.Uncertain ? "uncertain" : "failed",
                    delivery.State == DeliveryState.Sent ? "provider_confirmed" : "provider_failure", ct, correlationIdPresent: true,
                    threadIdPresent: !string.IsNullOrWhiteSpace(delivery.ParentZohoMessageId), providerMessageIdPresent: delivery.State == DeliveryState.Sent && !string.IsNullOrWhiteSpace(delivery.ZohoMessageId), count: 1,
                    idempotencyKey: $"thread-reply:{delivery.Id}:{delivery.State}");
            }
        }
        await db.SaveChangesAsync(ct);
        return delivery.State;
    }

    public async Task<DeliveryState> SendAsync(long conversationId, long? sourceMessageId, string parentZohoMessageId, string subject, string body, CancellationToken ct)
    {
        var key = $"{conversationId}:{sourceMessageId}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body))).ToLowerInvariant()}";
        var delivery = await db.ReplyDeliveries.SingleOrDefaultAsync(x => x.IdempotencyKey == key, ct);
        if (delivery?.State == DeliveryState.Sent) return DeliveryState.Sent;
        if (delivery is null)
        {
            delivery = new ReplyDelivery { ConversationId = conversationId, SourceMessageId = sourceMessageId, ParentZohoMessageId = parentZohoMessageId, Subject = subject, RecipientEmail = null, Body = body, IdempotencyKey = key, State = DeliveryState.Sending };
            db.ReplyDeliveries.Add(delivery); await db.SaveChangesAsync(ct);
        }
        else { delivery.State = DeliveryState.Sending; delivery.UpdatedAt = DateTime.UtcNow; await db.SaveChangesAsync(ct); }
        return await SendAsync(delivery, ct);
    }

    public async Task<bool?> ReconcileAsync(ReplyDelivery delivery, CancellationToken ct)
    {
        var result = await zoho.ReconcileReplyAsync(delivery.ParentZohoMessageId, delivery.IdempotencyKey, ct);
        if (result is null) return null;
        delivery.State = result.Value ? DeliveryState.Sent : DeliveryState.Failed;
        delivery.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return result;
    }
}

public sealed class QuoteMockupRevisionFlow(CrmDbContext db, IQuoteMockupProcessor processor, IReplyDelivery replies, ILogger<QuoteMockupRevisionFlow>? log = null) : IQuoteMockupRevisionFlow
{
    public async Task<bool> ExecuteAsync(MockupRevision revision, CancellationToken ct)
    {
        var quote = await db.Quotes.Include(x => x.Mockup).SingleOrDefaultAsync(x => x.Id == revision.QuoteRecordId, ct);
        if (revision.State == "Completed" && !string.IsNullOrWhiteSpace(revision.ProductId) && !string.IsNullOrWhiteSpace(revision.ProductUrl)) return true;
        if (quote is null) return Fail(revision, "quote_missing");
        quote.Mockup ??= new QuoteMockup { QuoteRecordId = quote.Id, State = "Pending", Document = "{}" };
        revision.State = "Running";
        await db.SaveChangesAsync(ct);
        try
        {
            var result = await processor.RunManualAsync(quote.Id, ct);
            var doc = await db.QuoteMockups.AsNoTracking().Where(x => x.QuoteRecordId == quote.Id).Select(x => x.Document).SingleAsync(ct);
            var parsed = System.Text.Json.JsonSerializer.Deserialize<MockupDocument>(doc, MockupPolicy.Json);
            var product = parsed?.Product?.Confirmed;
            if (product is null || !ShopifyGraphQL.ValidProductId(product.Id) || parsed?.Product?.Publication?.Published != true)
                return Fail(revision, result == "Missing" ? "processor_missing" : "product_not_ready");
            revision.ProductId = product.Id;
            revision.ProductUrl = "https://store.invalid/products/" + Uri.EscapeDataString(product.Handle);
            revision.State = "ProductReady";
            await db.SaveChangesAsync(ct);
            var source = await db.ZohoConversationMessages.AsNoTracking().SingleAsync(x => x.Id == revision.SourceMessageId, ct);
            var body = "Your mockup product is ready: " + revision.ProductUrl;
            if (!await replies.DeliverAsync(revision.ConversationId, revision.SourceMessageId, source.ZohoMessageId, "Your mockup is ready", body, ct)) return Fail(revision, "reply_delivery_failed");
            revision.State = "Completed";
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        { throw; }
        catch (Exception ex)
        { (log ?? NullLogger<QuoteMockupRevisionFlow>.Instance).LogError(ex, "Quote mockup revision flow failed. RevisionId {RevisionId}", revision.Id); return Fail(revision, "flow_failed"); }
    }
    private bool Fail(MockupRevision revision, string code)
    { revision.State = "Failed"; ProductionFlowTelemetry.Write(log ?? NullLogger<QuoteMockupRevisionFlow>.Instance, "revision-publish", "failed", "revision-" + revision.Id, code, state: "Failed"); return false; }
}

public sealed class ZohoAttachmentOrchestrator(AttachmentStorage storage, IConversationStore store, IZohoReadClient zoho)
{
    public async Task<int> FetchAsync(ZohoConversationMessage message, IReadOnlyList<ZohoRemoteAttachment> attachments, CancellationToken ct)
    {
        var count = 0;
        foreach (var remote in attachments)
        {
            try
            {
                await using var stream = await zoho.DownloadAttachmentAsync(remote.Id, ct);
                if (stream == Stream.Null) continue;
                var saved = await storage.StoreAsync(message, remote, stream, ct);
                await store.SaveAttachmentAsync(saved, ct); count++;
            }
            catch (InvalidDataException) { }
        }
        return count;
    }
}

public sealed class NoResponseReminderWorker(IServiceScopeFactory scopes, NoResponsePolicyOptions options, ILogger<NoResponseReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        options.Validate();
        if (!options.Enabled) { ProductionFlowTelemetry.Write(log, "terminal-reminder", "skipped", "reminder-worker", "disabled", state: "Unavailable", action: "reminder"); return; }
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromHours(1), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            // Reminder delivery remains policy-owned; scope creation prevents scoped DbContext capture.
            await using var scope = scopes.CreateAsyncScope();
            var operations = scope.ServiceProvider.GetRequiredService<ConversationOperations>();
            var processed = await operations.ProcessDueRemindersAsync(DateTime.UtcNow, ct);
            // Processor returns state changes, not provider-confirmed delivery evidence.
            ProductionFlowTelemetry.Write(log, "terminal-reminder", processed == 0 ? "skipped" : "uncertain", "reminder-worker", processed == 0 ? "no_eligible_reminder" : "delivery_confirmation_unavailable", state: processed == 0 ? "Unavailable" : "Uncertain", count: processed, action: "reminder");
        }
    }
}
