using System.Net.Http.Headers;
using System.Text.Json;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed record ZohoReplyResult(int ProviderRows, int Replies, int Duplicates, int Inserted, int Errors, string? FailureCode = null);

public sealed class ZohoReplyRuntime(IZohoReadClient client, ZohoMailOptions options, IConversationStore store, ILogger<ZohoReplyRuntime> log, ReplyMessageAnalysis? analysis = null) : IZohoReplyRuntime
{
    public async Task<ZohoReplyResult> PollOnceAsync(CancellationToken ct)
    {
        var correlationId = "reply-runtime-" + Guid.NewGuid().ToString("N");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            options.Validate();
            var recover = analysis is null ? [] : await analysis.PendingIdsAsync(ct);
            log.LogInformation("Zoho reply runtime phase. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {MessageIdPresent} {FolderIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "provider_read", "ReadAsync", "none", 0, 0, 0, 0, 0, false, false, false, false, stopwatch.ElapsedMilliseconds);
            IReadOnlyList<ZohoInboundEnvelope> rows;
            string? readFailure = null;
            try
            {
                rows = await client.ReadAsync(new ZohoPollingOptions { AccountId = options.AccountId }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                LogFailure(log, correlationId, "provider_read", "ReadAsync", ex, stopwatch.ElapsedMilliseconds);
                readFailure = ZohoPollDiagnostics.FailureCode(ex);
                if (analysis is null) return Failed(readFailure);
                rows = [];
            }
            var result = new ZohoReplyResult(rows.Count, 0, 0, 0, readFailure is null ? 0 : 1, readFailure);
            var attempted = new HashSet<long>();
            foreach (var candidate in rows)
            {
                if (string.Equals(candidate.Sender?.Trim(), options.SenderAddress.Trim(), StringComparison.OrdinalIgnoreCase) || !IsReply(candidate)) continue;
                result = result with { Replies = result.Replies + 1 };
                try
                {
                    if (analysis is not null && await analysis.AcceptAsync(candidate, ct) is { } accepted)
                    {
                        result = accepted.Inserted ? result with { Inserted = result.Inserted + 1 } : result with { Duplicates = result.Duplicates + 1 };
                        if (accepted.Pending && attempted.Add(accepted.Id)) result = await AnalyzeAsync(accepted.Id, result, ct);
                        continue;
                    }
                    var existingMessage = await store.ContainsMessageAsync(candidate.MessageId, ct);
                    if (existingMessage)
                    {
                        result = result with { Duplicates = result.Duplicates + 1 };
                        log.LogInformation("Zoho reply runtime result. {CorrelationId} {Component} {Stage} {Operation} {ContentFetchResult} {PersistInboundResult} {ImageFetchResult} {ImagePersistResult} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "duplicate_gate", "ContainsMessageAsync", "pending_backfill", "pending", "pending", "pending", stopwatch.ElapsedMilliseconds);
                    }
                    var messageFolderId = candidate.FolderId ?? options.FolderId;
                    if (messageFolderId.Length == 0) { result = result with { Errors = result.Errors + 1 }; continue; }
                    log.LogInformation("Zoho reply runtime phase. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {MessageIdPresent} {FolderIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "content_fetch", "GetContentAsync", "none", !string.IsNullOrWhiteSpace(candidate.MessageId), !string.IsNullOrWhiteSpace(messageFolderId), !string.IsNullOrWhiteSpace(candidate.InReplyTo), false, stopwatch.ElapsedMilliseconds);
                    ZohoMailContentResult content;
                    try { content = await client.GetContentAsync(messageFolderId, candidate.MessageId, ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        LogFailure(log, correlationId, "content_fetch", "GetContentAsync", ex, stopwatch.ElapsedMilliseconds, candidate, messageFolderId, result);
                        LogResult(log, correlationId, "content_fetch", "GetContentAsync", "failure", "not_run", "not_run", "not_run", stopwatch.ElapsedMilliseconds);
                        result = result with { Errors = result.Errors + 1, FailureCode = ZohoPollDiagnostics.FailureCode(ex) };
                        continue;
                    }
                    var body = content.Success ? content.Content ?? candidate.Body : candidate.Body;
                    log.LogInformation("Zoho reply runtime result. {CorrelationId} {Component} {Stage} {Operation} {ContentFetchResult} {PersistInboundResult} {ImageFetchResult} {ImagePersistResult} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "content_fetch", "GetContentAsync", content.Success ? "success" : "fallback", "not_run", "not_run", "not_run", stopwatch.ElapsedMilliseconds);
                    log.LogInformation("Zoho reply runtime phase. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {MessageIdPresent} {FolderIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "persist_inbound", "PersistInboundAsync", "none", result.ProviderRows, result.Replies, result.Inserted, result.Duplicates, result.Errors, !string.IsNullOrWhiteSpace(candidate.MessageId), !string.IsNullOrWhiteSpace(messageFolderId), !string.IsNullOrWhiteSpace(candidate.InReplyTo), false, stopwatch.ElapsedMilliseconds);
                    ZohoConversationMessage message;
                    try { message = await store.PersistInboundAsync(candidate with { Body = body }, ct); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        LogFailure(log, correlationId, "persist_inbound", "PersistInboundAsync", ex, stopwatch.ElapsedMilliseconds, candidate, messageFolderId, result);
                        LogResult(log, correlationId, "persist_inbound", "PersistInboundAsync", "success", "failure", "not_run", "not_run", stopwatch.ElapsedMilliseconds);
                        result = result with { Errors = result.Errors + 1, FailureCode = ZohoPollDiagnostics.FailureCode(ex) };
                        continue;
                    }
                    if (!existingMessage) result = result with { Inserted = result.Inserted + 1 };
                    log.LogInformation("Zoho reply runtime result. {CorrelationId} {Component} {Stage} {Operation} {ContentFetchResult} {PersistInboundResult} {ImageFetchResult} {ImagePersistResult} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "persist_inbound", "PersistInboundAsync", "success", "success", "not_run", "not_run", stopwatch.ElapsedMilliseconds);

                    ZohoReplyImagesResult images;
                    try
                    {
                        log.LogInformation("Zoho reply runtime phase. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {MessageIdPresent} {FolderIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "image_fetch", "GetReplyImagesAsync", "none", result.ProviderRows, result.Replies, result.Inserted, result.Duplicates, result.Errors, !string.IsNullOrWhiteSpace(candidate.MessageId), !string.IsNullOrWhiteSpace(messageFolderId), !string.IsNullOrWhiteSpace(candidate.InReplyTo), false, stopwatch.ElapsedMilliseconds);
                        images = await client.GetReplyImagesAsync(options.AccountId, messageFolderId, candidate.MessageId, body, ct);
                        log.LogInformation("Zoho reply runtime result. {CorrelationId} {Component} {Stage} {Operation} {ContentFetchResult} {PersistInboundResult} {ImageFetchResult} {ImagePersistResult} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "image_fetch", "GetReplyImagesAsync", "success", "success", "success", "not_run", stopwatch.ElapsedMilliseconds);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        LogFailure(log, correlationId, "image_fetch", "GetReplyImagesAsync", ex, stopwatch.ElapsedMilliseconds, candidate, messageFolderId, result);
                        LogResult(log, correlationId, "image_fetch", "GetReplyImagesAsync", "success", "success", "failure", "not_run", stopwatch.ElapsedMilliseconds);
                        result = result with { Errors = result.Errors + 1, FailureCode = ZohoPollDiagnostics.FailureCode(ex) };
                        continue;
                    }
                    try
                    {
                        log.LogInformation("Zoho reply runtime phase. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {MessageIdPresent} {FolderIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "image_persist", "SaveReplyImagesAsync", "none", result.ProviderRows, result.Replies, result.Inserted, result.Duplicates, result.Errors, !string.IsNullOrWhiteSpace(candidate.MessageId), !string.IsNullOrWhiteSpace(messageFolderId), !string.IsNullOrWhiteSpace(candidate.InReplyTo), false, stopwatch.ElapsedMilliseconds);
                        if (images.Images.Count > 0) await store.SaveReplyImagesAsync(message, messageFolderId, images.Images, ct);
                        log.LogInformation("Zoho reply runtime result. {CorrelationId} {Component} {Stage} {Operation} {ContentFetchResult} {PersistInboundResult} {ImageFetchResult} {ImagePersistResult} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "image_persist", "SaveReplyImagesAsync", "success", "success", "success", images.Images.Count > 0 ? "success" : "empty", stopwatch.ElapsedMilliseconds);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        LogFailure(log, correlationId, "image_persist", "SaveReplyImagesAsync", ex, stopwatch.ElapsedMilliseconds, candidate, messageFolderId, result);
                        LogResult(log, correlationId, "image_persist", "SaveReplyImagesAsync", "success", "success", "success", "failure", stopwatch.ElapsedMilliseconds);
                        result = result with { Errors = result.Errors + 1, FailureCode = ZohoPollDiagnostics.FailureCode(ex) };
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { var code = ZohoPollDiagnostics.FailureCode(ex); log.LogWarning("Zoho reply row failed. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ElapsedMs}", correlationId, "ZohoReplyRuntime", "worker_cycle", "row", code, stopwatch.ElapsedMilliseconds); result = result with { Errors = result.Errors + 1, FailureCode = code }; }
            }
            foreach (var id in recover)
                if (attempted.Add(id)) result = await AnalyzeAsync(id, result, ct);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JsonException)
        {
            LogFailure(log, correlationId, "worker_cycle", "PollOnceAsync", ex, stopwatch.ElapsedMilliseconds);
            return Failed(ZohoPollDiagnostics.FailureCode(ex));
        }
    }

    private async Task<ZohoReplyResult> AnalyzeAsync(long messageId, ZohoReplyResult result, CancellationToken ct)
    {
        try
        {
            return await analysis!.AnalyzeAsync(messageId, ct) ? result : result with { Errors = result.Errors + 1, FailureCode = "reply_analysis_retry" };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var code = ZohoPollDiagnostics.FailureCode(ex);
            log.LogWarning("Reply analysis failed. {Stage} {FailureCode} {ExceptionType}", "reply_analysis", code, ex.GetType().Name);
            return result with { Errors = result.Errors + 1, FailureCode = code };
        }
    }

    public Task<ZohoMailContentResult> GetContentAsync(string folderId, string messageId, CancellationToken ct) => client.GetContentAsync(folderId, messageId, ct);
    private static bool IsReply(ZohoInboundEnvelope x) => string.Equals(x.Status2, "reply", StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrWhiteSpace(x.Subject) && System.Text.RegularExpressions.Regex.IsMatch(x.Subject, @"^\s*(re|fw|fwd)\s*:", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) || x.Body.Contains("wrote:", StringComparison.OrdinalIgnoreCase) || x.Body.Contains("\nOn ", StringComparison.OrdinalIgnoreCase) || x.Body.Contains("\n>", StringComparison.Ordinal);
    private static void LogFailure(ILogger<ZohoReplyRuntime> log, string correlationId, string stage, string operation, Exception ex, long elapsedMs, ZohoInboundEnvelope? candidate = null, string? folderId = null, ZohoReplyResult? result = null)
    {
        log.LogWarning("Zoho reply runtime phase failed. {CorrelationId} {Component} {Stage} {Operation} {FailureCode} {ExceptionType} {ProviderRows} {Replies} {Inserted} {Duplicates} {Errors} {MessageIdPresent} {FolderIdPresent} {ConversationIdPresent} {QuoteIdPresent} {ElapsedMs}", correlationId, "ZohoReplyRuntime", stage, operation, ZohoPollDiagnostics.FailureCode(ex), ex.GetType().Name, result?.ProviderRows ?? 0, result?.Replies ?? 0, result?.Inserted ?? 0, result?.Duplicates ?? 0, result?.Errors ?? 1, !string.IsNullOrWhiteSpace(candidate?.MessageId), !string.IsNullOrWhiteSpace(folderId), !string.IsNullOrWhiteSpace(candidate?.InReplyTo), false, elapsedMs);
    }
    private static void LogResult(ILogger<ZohoReplyRuntime> log, string correlationId, string stage, string operation, string content, string persist, string imageFetch, string imagePersist, long elapsedMs) =>
        log.LogInformation("Zoho reply runtime result. {CorrelationId} {Component} {Stage} {Operation} {ContentFetchResult} {PersistInboundResult} {ImageFetchResult} {ImagePersistResult} {ElapsedMs}", correlationId, "ZohoReplyRuntime", stage, operation, content, persist, imageFetch, imagePersist, elapsedMs);
    private static ZohoReplyResult Failed(string code) => new(0, 0, 0, 0, 1, code);
}
