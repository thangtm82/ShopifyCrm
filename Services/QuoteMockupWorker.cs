using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed class QuoteMockupWorkerOptions
{
    // Independent of QuoteSync:Enabled and all Sign Customiser API credentials.
    public bool Enabled { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = 300;

    public TimeSpan PollInterval()
    {
        if (PollIntervalSeconds <= 0)
            throw new InvalidOperationException("QuoteMockupWorker:PollIntervalSeconds must be greater than zero.");
        return TimeSpan.FromSeconds(PollIntervalSeconds);
    }
}

public sealed class QuoteMockupWorker(IServiceScopeFactory scopes, QuoteMockupWorkerOptions options,
    IConfiguration config, ILogger<QuoteMockupWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) { log.LogInformation("Quote mockup worker disabled."); return; }
        if (string.IsNullOrWhiteSpace(config.GetConnectionString("Crm")))
        { log.LogError("Quote mockup worker requires Crm connection string. Worker stopped."); return; }

        using var timer = new PeriodicTimer(options.PollInterval());
        var firstIteration = true;
        log.LogInformation("Quote mockup worker started. IntervalSeconds={IntervalSeconds}.", options.PollIntervalSeconds);
        do
        {
            // Preserve the existing first-startup safety guard: enqueue may run immediately,
            // but existing/new jobs (including product work) are not processed until the next tick.
            var skipMockups = firstIteration;
            firstIteration = false;
            try { await EnqueueRecentAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Quote mockup enqueue failed ({ErrorType}). Next scheduled run retries.", ex.GetType().Name); }
            if (skipMockups)
            {
                log.LogInformation("Quote mockup worker processing skipped on startup; next tick can process jobs.");
                continue;
            }

            // A scan failure must not stop already committed jobs. Use an independent scope.
            try { await ProcessMockupsAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Mockup processing stopped at step {Step} ({ErrorType}); uncertain in-flight work requires review.", "process-mockups", ex.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task EnqueueRecentAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        long afterId = 0;
        var queued = 0;
        var review = 0;
        var recovered = 0;
        while (true)
        {
            var now = DateTime.UtcNow;
            var cutoff = now.AddHours(-1);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var ids = await db.Quotes.AsNoTracking()
                .Where(q => q.Id > afterId && q.CreatedAt <= now && (q.CreatedAt >= cutoff ||
                        q.ExternalId == 0 && q.Object == "requote" && q.RequoteIdempotencyKey != null &&
                        q.RequoteIdempotencyKey.StartsWith(QuoteRecord.ReplyRequoteKeyPrefix))
                    && ((q.Status == QuoteStatus.NewlySynced && q.Mockup == null && !q.History.Any(h => h.Actor != JobTimeline.Actor)) ||
                        (q.ExternalId == 0 && q.Object == "requote" && q.Type == "re_design" &&
                         q.Status == QuoteStatus.Accepted && q.Mockup != null && q.Mockup.State == "NeedsReview" &&
                         ((q.Mockup.Revision == 0 && q.Files.Any(f => f.Url != null && f.Url.EndsWith("&incomplete=1"))) ||
                           ((q.Mockup.Revision == 2 || q.Mockup.Revision == 3) &&
                            EF.Functions.JsonContains(q.Mockup.Document, "{\"failure\":{\"stage\":\"plan\",\"reason\":\"reply_no_usable_source\"}}"))))))
                .OrderBy(q => q.Id).Select(q => q.Id).Take(100).ToListAsync(ct);
            foreach (var id in ids)
            {
                // No shared API-sync advisory lock. Competing workers and import/manual writers
                // serialize on the quote row. Busy rows are revisited on the next scan.
                var quote = await db.Quotes.FromSqlInterpolated($"SELECT * FROM \"Quotes\" WHERE \"Id\" = {id} FOR UPDATE SKIP LOCKED").SingleOrDefaultAsync(ct);
                if (quote == null) continue;
                await db.Entry(quote).Reference(q => q.Mockup).LoadAsync(ct);
                await db.Entry(quote).Collection(q => q.History).LoadAsync(ct);
                await db.Entry(quote).Collection(q => q.Files).LoadAsync(ct);
                await db.Entry(quote).Collection(q => q.Responses).LoadAsync(ct);
                // Recheck eligibility and age after acquiring the row lock.
                var enqueueTime = DateTime.UtcNow;
                if (quote.Mockup is { } existing)
                {
                    // Only exact historical pre-provider reviews are eligible. Reuse the job ID,
                    // preserve history, and never reset claimed/paid work or existing artifacts.
                    var incompleteReview = MockupPolicy.CanRecoverLegacyIncompleteReply(quote, enqueueTime);
                    var mimeReview = MockupPolicy.CanRecoverLegacyMimeReview(quote, enqueueTime);
                    if ((!incompleteReview && !mimeReview) ||
                        await db.MockupArtifacts.AnyAsync(a => a.QuoteMockupId == existing.Id, ct)) continue;
                    if (mimeReview && !await QuoteImageSourceResolver.HasRecoverableGenericMimeSourceAsync(db, quote, ct))
                        continue;
                    var reopened = MockupPolicy.Enqueue(quote)!;
                    existing.State = reopened.State;
                    existing.Document = reopened.Document;
                    existing.Revision++;
                    existing.UpdatedAt = enqueueTime;
                    QuoteWorkflow.Change(quote, QuoteStatus.CreatingMockup,
                        mimeReview ? "Legacy generic-MIME reply source requeued after verified binary check; no previous paid request."
                            : "Legacy incomplete reply source requeued; each image will be verified before planning.");
                    recovered++;
                    continue;
                }
                var sourceReview = MockupPolicy.CanQueueReplySourceReview(quote, enqueueTime);
                if (!sourceReview && !MockupPolicy.CanAutoEnqueue(quote, enqueueTime)) continue;
                var mockup = MockupPolicy.Enqueue(quote);
                if (mockup == null) continue;
                QuoteWorkflow.Change(quote, sourceReview ? QuoteStatus.Accepted : QuoteStatus.CreatingMockup,
                    sourceReview ? MockupPolicy.ReviewReasonVi(quote) ?? "Reply source requires manual review."
                        : "Local mockup queued; no Shopify product created.");
                db.Add(mockup);
                if (mockup.State == "Pending") queued++;
                else if (mockup.State == "NeedsReview") review++;
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
            if (ids.Count < 100) break;
            afterId = ids[^1];
        }
        log.LogInformation("Quote mockup scan completed. Queued={Queued}, NeedsReview={NeedsReview}, Recovered={Recovered}.", queued, review, recovered);
    }

    public async Task ProcessMockupsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<IQuoteMockupProcessor>();
        // Recover committed Pending notifications and retry eligible existing product review
        // snapshots before new work, preserving the existing processor behavior.
        await scope.ServiceProvider.GetRequiredService<ClarificationEmail>().DispatchPendingAsync(ct);
        await processor.RetryProductsAsync(ct);
        // Bounded drain; leftovers continue next tick. In-flight states are never auto-reclaimed.
        var steps = 0;
        while (steps < 40 && await processor.StepAsync(ct)) steps++;
        log.LogInformation("Quote mockup processing completed. Steps={Steps}.", steps);
    }
}
