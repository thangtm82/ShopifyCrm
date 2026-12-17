using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ShopifyCrm.Services;

// Per-context guard: EF must never reopen the session holding the advisory lock.
// Npgsql does not replace a physical session inside an already-open connection.
public sealed class QuoteSyncSession : DbConnectionInterceptor
{
    DbConnection? pinned;
    int lost;
    public void Pin(DbConnection connection)
    {
        if (pinned != null) throw new InvalidOperationException("Sync session already pinned.");
        pinned = connection;
        connection.StateChange += OnStateChange;
        Ensure();
    }
    void OnStateChange(object? sender, StateChangeEventArgs e)
    {
        if (e.CurrentState != ConnectionState.Open) Interlocked.Exchange(ref lost, 1);
    }
    public void Ensure()
    {
        if (pinned == null || Volatile.Read(ref lost) != 0 || pinned.State != ConnectionState.Open)
            throw new InvalidOperationException("Sync lock session lost; abandon run.");
    }
    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (pinned != null) throw new InvalidOperationException("Sync lock session cannot reopen; abandon run.");
        return result;
    }
    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        => new(ConnectionOpening(connection, eventData, result));
}
