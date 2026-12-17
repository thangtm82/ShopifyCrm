namespace ShopifyCrm.Services;

public static class DatabaseMigrationStartup
{
    public static Task ApplyIfEnabledAsync(bool enabled, Func<CancellationToken, Task> migrate, CancellationToken cancellationToken = default)
        => enabled ? migrate(cancellationToken) : Task.CompletedTask;

    public static async Task MigrateAsync(Func<CancellationToken, Task> migrate, Serilog.ILogger logger, CancellationToken cancellationToken = default, bool configuredOptIn = false, string? correlationId = null)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        correlationId ??= "startup-" + Guid.NewGuid().ToString("N");
        try
        {
            await migrate(cancellationToken);
            SafeLogging.RecordDatabaseMigrationCompleted(logger, configuredOptIn, timer.ElapsedMilliseconds, correlationId: correlationId);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("PendingModelChangesWarning", StringComparison.Ordinal) || ex.Message.Contains("pending changes", StringComparison.OrdinalIgnoreCase))
        {
            SafeLogging.RecordDatabaseMigrationFailure(logger, ex, configuredOptIn, correlationId, fatalCorrelationId: correlationId);
            throw;
        }
    }
}