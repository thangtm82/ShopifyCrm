using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public class QuoteSyncWorker(IServiceScopeFactory scopes, QuoteSyncOptions options, IConfiguration config, ILogger<QuoteSyncWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) { log.LogInformation("Quote sync disabled."); return; }
        if (string.IsNullOrWhiteSpace(options.ApiKey) || string.IsNullOrWhiteSpace(options.Store) ||
            string.IsNullOrWhiteSpace(config.GetConnectionString("Crm")) || !Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo))
        { log.LogError("Quote sync requires API key, single store identity, HTTPS API URL and Crm connection string. Sync stopped."); return; }
        //using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        var firstIteration = true;
        do
        {
            // Every worker startup skips all mockup work, including pending jobs, on its first sync
            // invocation. Consume the skip even if sync fails; the next scheduled tick may process.
            var skipMockups = firstIteration;
            firstIteration = false;
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            // Never log payloads, URLs, connection strings or exception messages containing PII.
            catch (Exception ex) { log.LogError(ex, "Quote sync failed ({ErrorType}); checkpoint unchanged. Next scheduled run retries.", ex.GetType().Name); }
            if (skipMockups) continue;
            // Separate context and committed checkpoint: expensive work never runs in sync page transaction.
            try { await ProcessMockupsAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Mockup processing stopped at step {Step} ({ErrorType}); uncertain in-flight work requires review.", "process-mockups", ex.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
    public async Task ProcessMockupsAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var processor = scope.ServiceProvider.GetRequiredService<IQuoteMockupProcessor>();
        // Recover committed Pending notifications after crash/configuration repair, independently of AI.
        await scope.ServiceProvider.GetRequiredService<ClarificationEmail>().DispatchPendingAsync(ct);
        // Retry only review snapshots already present at round entry, before new work can fail.
        await processor.RetryProductsAsync(ct);
        // Bounded drain; leftovers continue next five-minute tick. In-flight states never auto-reclaimed.
        for (var i = 0; i < 40 && await processor.StepAsync(ct); i++) { }
    }
    private static async Task EnqueueRecentAsync(CrmDbContext db, CancellationToken ct)
    {
        long afterId = 0;
        while (true)
        {
            // Capture current UTC after API sync, not its possibly stale start/checkpoint timestamp.
            var now = DateTime.UtcNow;
            var cutoff = now.AddHours(-1);
            db.SyncSession.Ensure();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var ids = await db.Quotes.AsNoTracking()
                .Where(q => q.Id > afterId && q.CreatedAt <= now && (q.CreatedAt >= cutoff ||
                        q.ExternalId == 0 && q.Object == "requote" && q.RequoteIdempotencyKey!.StartsWith(QuoteRecord.ReplyRequoteKeyPrefix))
                    && q.Status == QuoteStatus.NewlySynced && q.Mockup == null && !q.History.Any(h => h.Actor != JobTimeline.Actor))
                .OrderBy(q => q.Id).Select(q => q.Id).Take(100).ToListAsync(ct);
            foreach (var id in ids)
            {
                // Serialize with manual status/enqueue writers; recheck guards after obtaining lock.
                var quote = await db.Quotes.FromSqlInterpolated($"SELECT * FROM \"Quotes\" WHERE \"Id\" = {id} FOR UPDATE").SingleAsync(ct);
                await db.Entry(quote).Reference(q => q.Mockup).LoadAsync(ct);
                await db.Entry(quote).Collection(q => q.History).LoadAsync(ct);
                await db.Entry(quote).Collection(q => q.Files).LoadAsync(ct);
                await db.Entry(quote).Collection(q => q.Responses).LoadAsync(ct);
                // Long sync/batch or lock wait must not bill an already expired quote.
                var enqueueTime = DateTime.UtcNow;
                var sourceReview = MockupPolicy.CanQueueReplySourceReview(quote, enqueueTime);
                if (!sourceReview && !MockupPolicy.CanAutoEnqueue(quote, enqueueTime)) continue;
                var mockup = MockupPolicy.Enqueue(quote);
                if (mockup == null) continue;
                QuoteWorkflow.Change(quote, sourceReview ? QuoteStatus.Accepted : QuoteStatus.CreatingMockup,
                    sourceReview ? MockupPolicy.ReviewReasonVi(quote) ?? "Reply source requires manual review."
                        : "Local mockup queued; no Shopify product created.");
                db.Add(mockup);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
            if (ids.Count < 100) break;
            afterId = ids[^1];
        }
    }
    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var api = scope.ServiceProvider.GetRequiredService<SignCustomiserApi>();

        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (new NpgsqlConnectionStringBuilder(connection.ConnectionString).Multiplexing)
            throw new InvalidOperationException("Quote sync requires a dedicated non-multiplexed session.");
        await db.Database.OpenConnectionAsync(ct);
        db.SyncSession.Pin(connection);
        const long lockId = 831904672192L;
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT pg_try_advisory_lock({lockId})";
        var released = false;
        try
        {
            var acquired = await command.ExecuteScalarAsync(ct);
            if (Equals(acquired, false)) { released = true; return; }
            if (!Equals(acquired, true)) throw new InvalidOperationException("Unknown sync lock acquisition result.");
            db.SyncSession.Ensure();
            var state = await db.QuoteSyncStates.SingleOrDefaultAsync(ct);
            if (state == null)
            {
                state = new QuoteSyncState { Store = options.Store };
                db.Add(state); await db.SaveChangesAsync(ct);
            }
            if (!string.Equals(state.Store, options.Store, StringComparison.Ordinal)) throw new InvalidOperationException("Database bound to another store.");
            var end = DateTime.UtcNow;
            var start = state.CompletedThrough?.AddMinutes(-5);
            string? cursor = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            do
            {
                var page = await api.GetPageAsync(start, end, cursor, ct);
                if (page.NextCursor != null && !seen.Add(page.NextCursor)) throw new InvalidDataException("Repeated cursor.");
                // Validate entire page before any mutation. Never erase children on malformed data.
                var incoming = page.Data.Select(x => QuoteMapping.Parse(x, DateTime.UtcNow)).ToList();
                if (incoming.Select(x => x.ExternalId).Distinct().Count() != incoming.Count) throw new InvalidDataException("Duplicate quote in page.");
                db.SyncSession.Ensure();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                foreach (var item in incoming)
                {
                    // Source created_at only. Still consume every page/cursor and commit checkpoint normally.
                    if (!MockupPolicy.IsRecentSource(item.CreatedAt, DateTime.UtcNow)) continue;
                    var existing = await db.Quotes.Include(x => x.Responses).Include(x => x.Files).SingleOrDefaultAsync(x => x.ExternalId == item.ExternalId, ct);
                    if (existing == null)
                    {
                        db.Add(item);
                        JobTimeline.Add(item, "import", "succeeded");
                        QuoteWorkflow.OnNewWithoutImage(item);
                    }
                    else
                    {
                        db.RemoveRange(existing.Responses); db.RemoveRange(existing.Files);
                        // Remove old ordered rows before inserting replacement positions (unique constraint).
                        await db.SaveChangesAsync(ct);
                        QuoteMapping.Apply(existing, item);
                        JobTimeline.Add(existing, "sync", "succeeded");
                    }
                }
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                db.ChangeTracker.Clear();
                cursor = page.NextCursor;
            } while (cursor != null);
            // Local scan also finds overlooked rows absent from incremental API pages. Bootstrap uses
            // the same creation window; ExecuteAsync still skips ALL processing on its first iteration.
            await EnqueueRecentAsync(db, ct);
            db.SyncSession.Ensure();
            state = await db.QuoteSyncStates.SingleAsync(ct);
            state.CompletedThrough = end;
            await db.SaveChangesAsync(ct);
            log.LogInformation("Quote sync window completed.");
        }
        finally
        {
            try
            {
                if (!released)
                {
                    db.SyncSession.Ensure();
                    command.CommandText = $"SELECT pg_advisory_unlock({lockId})";
                    released = Equals(await command.ExecuteScalarAsync(CancellationToken.None), true);
                    if (!released) throw new InvalidOperationException("Sync lock ownership lost.");
                }
            }
            finally
            {
                // Unknown acquisition/unlock outcome must not return a possibly locked session to pool.
                if (!released) NpgsqlConnection.ClearPool(connection);
                await db.Database.CloseConnectionAsync();
            }
        }
    }
}
