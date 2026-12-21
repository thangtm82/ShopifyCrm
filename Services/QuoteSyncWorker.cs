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
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogError(ex, "Quote sync failed ({ErrorType}); checkpoint unchanged. Next scheduled run retries.", ex.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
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
                    // The independent mockup worker locks the same quote before reading its
                    // source metadata. Serialize child replacement with enqueue/status writers.
                    var existing = await db.Quotes.FromSqlInterpolated($"SELECT * FROM \"Quotes\" WHERE \"ExternalId\" = {item.ExternalId} FOR UPDATE").SingleOrDefaultAsync(ct);
                    if (existing == null)
                    {
                        db.Add(item);
                        JobTimeline.Add(item, "import", "succeeded");
                        QuoteWorkflow.OnNewWithoutImage(item);
                    }
                    else
                    {
                        await db.Entry(existing).Collection(x => x.Responses).LoadAsync(ct);
                        await db.Entry(existing).Collection(x => x.Files).LoadAsync(ct);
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
            // Checkpoint tracks only committed vendor API pages, never local mockup work.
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
