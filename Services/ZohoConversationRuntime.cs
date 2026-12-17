using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

internal static class ZohoPollDiagnostics
{
    public static string CorrelationId() => "poll-" + Guid.NewGuid().ToString("N");
    public static string FailureCode(Exception exception)
    {
        var text = exception.ToString();
        if (text.Contains("unique_violation", StringComparison.OrdinalIgnoreCase)) return "unique_violation";
        if (text.Contains("missing_table", StringComparison.OrdinalIgnoreCase)) return "missing_table";
        if (text.Contains("connection_failure", StringComparison.OrdinalIgnoreCase)) return "connection_failure";
        if (text.Contains("pending_model_changes", StringComparison.OrdinalIgnoreCase)) return "pending_model_changes";
        return exception switch
        {
        OperationCanceledException => "operation_canceled",
        InvalidOperationException ex when ex.Message.Contains("pending", StringComparison.OrdinalIgnoreCase) => "pending_model_changes",
        InvalidOperationException => "configuration_failure",
        System.Text.Json.JsonException => "serialization_failure",
        Microsoft.EntityFrameworkCore.DbUpdateException ex => DatabaseCategory(ex.InnerException ?? ex),
        System.Data.Common.DbException ex => DatabaseCategory(ex),
        HttpRequestException => "provider_failure",
        InvalidDataException => "invalid_provider_data",
        _ => "unknown_failure"
        };
    }

    private static string DatabaseCategory(Exception exception)
    {
        var text = exception.GetType().Name + " " + exception.Message;
        if (text.Contains("unique", StringComparison.OrdinalIgnoreCase) || text.Contains("duplicate", StringComparison.OrdinalIgnoreCase)) return "unique_violation";
        if (text.Contains("does not exist", StringComparison.OrdinalIgnoreCase) || text.Contains("missing", StringComparison.OrdinalIgnoreCase)) return "missing_table";
        if (text.Contains("connect", StringComparison.OrdinalIgnoreCase) || text.Contains("timeout", StringComparison.OrdinalIgnoreCase)) return "connection_failure";
        return "database_failure";
    }
}

public sealed class ZohoPollingOptions
{
    public int PollIntervalSeconds { get; set; } = 60;
    public string AccountId { get; set; } = "";
    public string FolderId { get; set; } = "";

    // Anywhere search includes read replies; bounded pages prevent old-mailbox import.
    public string Search { get; set; } = "is:anywhere";
    public int PageSize { get; set; } = 50;
    public int MaxPages { get; set; } = 2;
    public int MaxBodyBytes { get; set; } = 262_144;
    public void Validate() { PollIntervalSeconds = Math.Clamp(PollIntervalSeconds, 30, 300); PageSize = Math.Clamp(PageSize, 1, 100); MaxPages = Math.Clamp(MaxPages, 1, 4); MaxBodyBytes = Math.Clamp(MaxBodyBytes, 1024, 1_048_576); }
}
public sealed record ZohoInboundEnvelope(string MessageId, string? InReplyTo, string? References, string? Token, string Body, IReadOnlyList<ZohoRemoteAttachment> Attachments, string? Subject = null, string? Sender = null, string? Status2 = null, DateTime? ProviderReceivedAt = null, string? FolderId = null, bool ReplyAnalysisPending = false);
public sealed record ZohoRemoteAttachment(string Id, string FileName, string ContentType, long Size);
public sealed record ZohoPollResult(int ProviderRows, int Duplicates, int Inserted, int Errors)
{
    public int Reconciled { get; init; }
}
public enum InboundDuplicateOutcome { Duplicate, Reconciled }
public sealed record ZohoReadResult(IReadOnlyList<ZohoInboundEnvelope> Rows, string? FailureCode = null);
public sealed record ZohoReplyImagePayload(string Kind, string? Id, string? ContentId, string FileName, string? ContentType, byte[] Content, string? FailureCode = null);
public sealed record ZohoReplyImagesResult(IReadOnlyList<ZohoReplyImagePayload> Images, string? FailureCode = null, bool HasArtworkCandidates = false);

public interface IZohoReadClient
{
    Task<ZohoMailContentResult> GetVerifiedReplyContentAsync(string folderId, string messageId, CancellationToken ct) => Task.FromResult(new ZohoMailContentResult(false, FailureCode: "unsupported"));
    Task<ZohoReplyImagesResult> GetVerifiedReplyImagesAsync(string accountId, string folderId, string messageId, string body, CancellationToken ct) => Task.FromResult(new ZohoReplyImagesResult([], "unsupported"));
    Task<IReadOnlyList<ZohoInboundEnvelope>> ReadAsync(ZohoPollingOptions options, CancellationToken ct);
    Task<Stream> DownloadAttachmentAsync(string id, CancellationToken ct);
    Task<ZohoMailResult> ReplyAsync(string messageId, string subject, string body, CancellationToken ct);
    Task<ZohoMailContentResult> GetContentAsync(string folderId, string messageId, CancellationToken ct) => Task.FromResult(new ZohoMailContentResult(false, null, "unsupported"));
    Task<ZohoReplyImagesResult> GetReplyImagesAsync(string accountId, string folderId, string messageId, CancellationToken ct) => Task.FromResult(new ZohoReplyImagesResult([], "unsupported"));
    Task<ZohoReplyImagesResult> GetReplyImagesAsync(string accountId, string folderId, string messageId, string body, CancellationToken ct) => GetReplyImagesAsync(accountId, folderId, messageId, ct);
    Task<bool?> ReconcileReplyAsync(string parentMessageId, string idempotencyKey, CancellationToken ct) => Task.FromResult<bool?>(null);
}
public interface IZohoReadStatusClient
{
    Task<ZohoReadResult> ReadWithStatusAsync(ZohoPollingOptions options, CancellationToken ct);
}
public interface IConversationStore
{
    Task<bool> ContainsMessageAsync(string messageId, CancellationToken ct);
    Task<InboundDuplicateOutcome> ReconcileInboundAsync(ZohoInboundEnvelope inbound, CancellationToken ct) => Task.FromResult(InboundDuplicateOutcome.Duplicate);
    Task<ZohoConversationMessage> PersistInboundAsync(ZohoInboundEnvelope inbound, CancellationToken ct);
    Task<IReadOnlyList<ZohoConversationMessage>> GetThreadAsync(ZohoConversationMessage message, CancellationToken ct);
    Task SaveAnalysisAsync(ZohoConversationMessage message, AiDecision decision, CancellationToken ct);
    Task MarkStateAsync(ZohoConversationMessage message, ConversationState state, CancellationToken ct);
    Task<bool> TryClaimConversationAsync(long conversationId, long expectedVersion, CancellationToken ct) => Task.FromResult(true);
    Task SaveAttachmentAsync(ZohoAttachment attachment, CancellationToken ct) => Task.CompletedTask;
    Task SaveReplyImagesAsync(ZohoConversationMessage message, string folderId, IReadOnlyList<ZohoReplyImagePayload> images, CancellationToken ct) => Task.CompletedTask;
    Task SaveRevisionAsync(MockupRevision revision, CancellationToken ct) => Task.CompletedTask;
    Task<QuoteRecord?> CreateRequoteAsync(ZohoConversationMessage message, AiDecision decision, IReadOnlyList<ZohoAttachment> images, CancellationToken ct) => Task.FromResult<QuoteRecord?>(null);
    Task<MockupRevision?> FindRevisionAsync(long conversationId, long sourceMessageId, string promptHash, CancellationToken ct) => Task.FromResult<MockupRevision?>(null);
    Task RecordTelemetryAsync(long quoteId, string stage, string outcome, string code, bool threadIdPresent, int count, CancellationToken ct) => Task.CompletedTask;
}
public interface IQuoteMockupRevisionFlow { Task<bool> ExecuteAsync(MockupRevision revision, CancellationToken ct); }
public sealed class ZohoConversationPoller : BackgroundService
{
    private readonly IServiceScopeFactory? scopes;
    private readonly IZohoReadClient client;
    private readonly ConversationOptions limits;
    private readonly ZohoPollingOptions options;
    private readonly ILogger<ZohoConversationPoller> log;
    private IConversationStore? directStore;

    [ActivatorUtilitiesConstructor]
    public ZohoConversationPoller(IServiceScopeFactory scopes, IZohoReadClient client, ConversationOptions limits, ZohoPollingOptions options, ILogger<ZohoConversationPoller> log)
    {
        this.scopes = scopes;
        this.client = client;
        this.limits = limits;
        this.options = options;
        this.log = log;
    }

    private ZohoConversationPoller(IZohoReadClient client, IConversationStore store, ConversationOptions limits, ZohoPollingOptions options, ILogger<ZohoConversationPoller> log)
    {
        this.client = client;
        this.limits = limits;
        this.options = options;
        this.log = log;
        directStore = store;
    }

    public static ZohoConversationPoller CreateForDirectStore(IZohoReadClient client, IConversationStore store, ConversationOptions limits, ZohoPollingOptions options, ILogger<ZohoConversationPoller> log) =>
        new(client, store, limits, options, log);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        options.Validate();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.PollIntervalSeconds));
        do { await PollOnceAsync(stoppingToken); } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
    public async Task<int> PollOnceAsync(CancellationToken ct)
    {
        return (await PollOnceDetailedAsync(ct)).Inserted;
    }
    public async Task<ZohoPollResult> PollOnceDetailedAsync(CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var providerRows = 0; var duplicates = 0; var reconciled = 0; var inserted = 0; var errors = 0;
        var correlationId = ZohoPollDiagnostics.CorrelationId();
        log.LogInformation("Zoho poll started. {EventKind} {CorrelationId}", "ZohoPollStarted", correlationId);
        ProductionFlowTelemetry.Write(log, "inbound-poll", "started", correlationId, "zoho", count: 0);
        IReadOnlyList<ZohoInboundEnvelope> rows;
        try
        {
            var read = client is IZohoReadStatusClient statusClient ? await statusClient.ReadWithStatusAsync(options, ct) : new ZohoReadResult(await client.ReadAsync(options, ct));
            if (read.FailureCode is not null)
            {
                ProductionFlowTelemetry.Write(log, "inbound-poll", "failed", correlationId, read.FailureCode, count: 1);
                log.LogWarning("Zoho poll failed. {EventKind} {CorrelationId} {FailureCode} {ElapsedMs}", "ZohoPollFailed", correlationId, read.FailureCode, stopwatch.ElapsedMilliseconds);
                return new(0, 0, 0, 1);
            }
            rows = read.Rows;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { log.LogError(ex, "Zoho poll failed. {EventKind} {CorrelationId} {FailureCode} {ElapsedMs}", "ZohoPollFailed", correlationId, "provider_failure", stopwatch.ElapsedMilliseconds); ProductionFlowTelemetry.Write(log, "inbound-poll", "failed", correlationId, "provider_failure", count: 1); return new(0, 0, 0, 1); }
        foreach (var inbound in rows)
        {
            providerRows++;
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(inbound.MessageId)) continue;
            var stage = "resolve_store";
            var operation = "resolve_store";
            try
            {
                using var scope = directStore is null ? scopes!.CreateScope() : null;
                var scopedStore = directStore ?? scope!.ServiceProvider.GetRequiredService<IConversationStore>();
                operation = "contains_message";
                if (await scopedStore.ContainsMessageAsync(inbound.MessageId, ct))
                {
                    operation = "reconcile_inbound";
                    if (await scopedStore.ReconcileInboundAsync(inbound, ct) == InboundDuplicateOutcome.Reconciled) reconciled++; else duplicates++;
                    var existing = await scopedStore.PersistInboundAsync(inbound, ct);
                    await SaveReplyImagesAsync(scopedStore, existing, inbound, ct);
                    continue;
                }
                var bounded = inbound with { Body = inbound.Body.Length > limits.MaxBodyBytes ? inbound.Body[..limits.MaxBodyBytes] : inbound.Body };
                stage = "persist_inbound"; operation = "PersistInboundAsync";
                var message = await scopedStore.PersistInboundAsync(bounded, ct);
                inserted++;
                try
                {
                    var folderId = inbound.FolderId ?? "";
                    await SaveReplyImagesAsync(scopedStore, message, inbound, ct);
                }
                catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or InvalidDataException)
                {
                    log.LogWarning("Zoho reply images failed. {EventKind} {FailureCode}", "ZohoReplyImagesFailed", ZohoPollDiagnostics.FailureCode(exception));
                }
                stage = "orchestrator"; operation = "resolve_or_process";
                if (scope?.ServiceProvider.GetService<ConversationOrchestrator>() is { } orchestrator)
                {
                    operation = "ProcessAsync";
                    await orchestrator.ProcessAsync(message, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                errors++;
                log.LogWarning("Zoho inbound row failed. {EventKind} {Component} {CorrelationId} {FailureCode} {Operation} {Stage} {MessageIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}",
                    "ZohoInboundRowFailed", "ZohoConversationPoller", correlationId, ZohoPollDiagnostics.FailureCode(exception), operation, stage,
                    !string.IsNullOrWhiteSpace(inbound.MessageId), !string.IsNullOrWhiteSpace(inbound.InReplyTo), false, stopwatch.ElapsedMilliseconds);
            }
        }
        ProductionFlowTelemetry.Write(log, "inbound-poll", errors == 0 ? "succeeded" : "uncertain", correlationId, "poll_complete", count: providerRows + inserted + duplicates + errors);
        log.LogInformation("Zoho poll completed. {EventKind} {CorrelationId} {ProviderRows} {Duplicates} {Reconciled} {Inserted} {Errors} {ElapsedMs}", "ZohoPollCompleted", correlationId, providerRows, duplicates, reconciled, inserted, errors, stopwatch.ElapsedMilliseconds);
        return new(providerRows, duplicates, inserted, errors) { Reconciled = reconciled };
    }

    private async Task SaveReplyImagesAsync(IConversationStore store, ZohoConversationMessage message, ZohoInboundEnvelope inbound, CancellationToken ct)
    {
        var folderId = inbound.FolderId ?? "";
        var images = await client.GetReplyImagesAsync(options.AccountId, folderId, message.ZohoMessageId, inbound.Body, ct);
        if (images.Images.Count > 0) await store.SaveReplyImagesAsync(message, folderId, images.Images, ct);
    }
}
public sealed class AttachmentStorage(ConversationOptions options)
{
    public async Task<ZohoAttachment> StoreAsync(ZohoConversationMessage message, ZohoRemoteAttachment remote, Stream content, CancellationToken ct)
    {
        if (!AttachmentPolicy.Accept(remote.ContentType, remote.Size, message.Attachments.Count + 1, options)) throw new InvalidDataException("attachment_rejected");
        var name = AttachmentPolicy.SafeName(remote.FileName);
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("attachment_filename");
        var root = string.IsNullOrWhiteSpace(options.StoragePath) ? Path.Combine(AppContext.BaseDirectory, "App_Data", "zoho-attachments") : options.StoragePath;
        Directory.CreateDirectory(root); var path = Path.Combine(root, Guid.NewGuid().ToString("N") + "-" + name);
        try
        {
            await using var output = File.Create(path);
            await CopyBoundedAsync(content, output, options.MaxAttachmentBytes, ct);
            if (new FileInfo(path).Length == 0) throw new InvalidDataException("attachment_empty");
            ValidateImage(path, remote.ContentType);
        }
        catch
        {
            if (File.Exists(path)) File.Delete(path);
            throw;
        }
        var attachment = new ZohoAttachment { MessageId = message.Id, FileName = name, ContentType = remote.ContentType, Size = new FileInfo(path).Length, StoredPath = path };
        await using var input = File.OpenRead(path); attachment.Sha256 = Convert.ToHexString(await SHA256.HashDataAsync(input, ct)).ToLowerInvariant(); return attachment;
    }
    private static void ValidateImage(string path, string contentType)
    {
        Span<byte> h = stackalloc byte[12];
        using var input = File.OpenRead(path); var read = input.Read(h);
        var ok = contentType.ToLowerInvariant() switch
        {
            "image/png" => read >= 8 && h[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            "image/jpeg" => read >= 3 && h[0] == 0xff && h[1] == 0xd8 && h[2] == 0xff,
            "image/webp" => read >= 12 && h[..4].SequenceEqual("RIFF"u8) && h[8..12].SequenceEqual("WEBP"u8),
            _ => false
        };
        if (!ok) { File.Delete(path); throw new InvalidDataException("attachment_invalid_image"); }
    }
    private static async Task CopyBoundedAsync(Stream input, Stream output, long maxBytes, CancellationToken ct)
    {
        var buffer = new byte[81920]; long total = 0; int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new InvalidDataException("attachment_too_large");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }
}
public enum ConversationProcessOutcome
{
    Processed,
    MissingConversation,
    AlreadyClaimed
}

public sealed class ConversationOrchestrator(IConversationStore store, IConversationAi ai, IQuoteMockupRevisionFlow revisions, IZohoReadClient zoho, IReplyDelivery replies, ILogger<ConversationOrchestrator> log)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);
    public async Task<ConversationProcessOutcome> ProcessAsync(ZohoConversationMessage message, CancellationToken ct)
    {
        var thread = await store.GetThreadAsync(message, ct); var key = thread.FirstOrDefault()?.Conversation?.ThreadId ?? message.ConversationId.ToString();
        var correlationId = "conversation-" + message.ConversationId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ProductionFlowTelemetry.Write(log, "conversation-match", "started", correlationId, "thread_match", threadIdPresent: !string.IsNullOrWhiteSpace(thread.FirstOrDefault()?.Conversation?.ThreadId));
        var conversation = thread.FirstOrDefault()?.Conversation;
        if (conversation is null) { ProductionFlowTelemetry.Write(log, "conversation-match", "failed", correlationId, "missing_conversation"); return ConversationProcessOutcome.MissingConversation; }
        if (!await store.TryClaimConversationAsync(conversation.Id, conversation.Version, ct)) { ProductionFlowTelemetry.Write(log, "conversation-match", "skipped", correlationId, "already_claimed"); return ConversationProcessOutcome.AlreadyClaimed; }
        ProductionFlowTelemetry.Write(log, "conversation-match", "succeeded", correlationId, "thread_match", threadIdPresent: !string.IsNullOrWhiteSpace(conversation.ThreadId));
        var gate = locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1)); await gate.WaitAsync(ct);
        try
        {
            await store.MarkStateAsync(message, ConversationState.Analyzing, ct);
            var turns = ConversationTurnFormatter.Format(thread);
            var decision = await ai.AnalyzeAsync("bounded conversation", turns, "current product", thread.SelectMany(x => x.Attachments).Where(x => !x.Rejected).Select(x => $"{x.FileName}|{x.ContentType}|{x.Size}|{x.Sha256}|{x.StoredPath}").Take(20).ToList(), ct);
            await store.SaveAnalysisAsync(message, decision, ct);
            ProductionFlowTelemetry.Write(log, "analysis", "succeeded", correlationId, "persisted", "Analyzing", intent: decision.Intent, confidence: decision.Confidence, manualReview: decision.NeedsHumanReview);
            var providerFailure = decision.Reason is "provider_http_failure" or "malformed_provider_response" or "invalid_or_unsafe";
            var plan = IntentDecisionEngine.Decide(decision.Intent, conversation.QuoteRecordId is not null, providerFailure);
            ProductionFlowTelemetry.Write(log, "decision-action", "succeeded", correlationId, "intent-plan", decision: plan.Decision.ToString(), action: plan.Decision.ToString());
            if (plan.Decision == IntentDecision.KEEP_UNCHANGED)
            {
                await store.MarkStateAsync(message, plan.Reason is "unclear_intent" or "provider_failure" or "missing_reply_data" or "quote_required" ? ConversationState.WaitingHuman : ConversationState.WaitingCustomer, ct);
                return ConversationProcessOutcome.Processed;
            }
            var persistedImages = thread.SelectMany(x => x.Attachments).Where(x => !x.Rejected && x.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(x.StoredPath) && !string.IsNullOrWhiteSpace(x.Sha256)).Take(5).ToList();
            var source = message.Attachments.FirstOrDefault(x => !x.Rejected &&
                (x.ContentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
                 x.ContentType.Equals("image/png", StringComparison.OrdinalIgnoreCase) ||
                 x.ContentType.Equals("image/webp", StringComparison.OrdinalIgnoreCase)) &&
                x.MessageId == message.Id && !string.IsNullOrWhiteSpace(x.StoredPath) &&
                !string.IsNullOrWhiteSpace(x.Sha256));
            if (source is null)
            {
                await store.MarkStateAsync(message, ConversationState.WaitingHuman, ct);
                return ConversationProcessOutcome.Processed;
            }
            var requote = await store.CreateRequoteAsync(message, decision, persistedImages, ct);
            if (requote is null) { await store.MarkStateAsync(message, ConversationState.WaitingHuman, ct); return ConversationProcessOutcome.Processed; }
            var quoteRecordId = requote.Id;
            var promptHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(decision.RequestedChanges))).ToLowerInvariant();
            var revision = await store.FindRevisionAsync(message.ConversationId, message.Id, promptHash, ct);
            if (revision is null)
            {
                await store.MarkStateAsync(message, ConversationState.MockupQueued, ct);
                revision = new MockupRevision { SourceMessageId = message.Id, ConversationId = message.ConversationId, SourceAttachmentId = source.Id, SourceAttachmentPath = source.StoredPath, SourceAttachmentHash = source.Sha256, QuoteRecordId = quoteRecordId, RequestedChanges = decision.RequestedChanges, PromptHash = promptHash };
                await store.SaveRevisionAsync(revision, ct);
            }
            if (!await revisions.ExecuteAsync(revision, ct)) await store.MarkStateAsync(message, ConversationState.WaitingHuman, ct);
            return ConversationProcessOutcome.Processed;
        }
        finally { gate.Release(); }
        return ConversationProcessOutcome.Processed;
    }
}

public static class ConversationTurnFormatter
{
    public static IReadOnlyList<string> Format(IEnumerable<ZohoConversationMessage> messages) => messages
        .OrderBy(x => x.ReceivedAt).TakeLast(8)
        .Select(x => $"[{(x.IsInbound ? "inbound" : "outbound")}] messageId={x.Id}; receivedAt={x.ReceivedAt:O}; body={x.Body}")
        .ToList();
}
