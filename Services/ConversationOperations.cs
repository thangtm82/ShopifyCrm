using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed class NoResponsePolicyOptions
{
    public bool Enabled { get; set; }
    public int FirstReminderHours { get; set; } = 24;
    public int SecondReminderHours { get; set; } = 72;
    public void Validate()
    {
        FirstReminderHours = Math.Clamp(FirstReminderHours, 1, 168);
        SecondReminderHours = Math.Clamp(SecondReminderHours, FirstReminderHours + 1, 336);
    }
}

public sealed record ReminderDecision(bool Send, int Stage, string Reason);

public static class NoResponsePolicy
{
    public static ReminderDecision Evaluate(NoResponsePolicyOptions options, DateTime lastActivityUtc, DateTime nowUtc,
        bool optedOut, bool replied, bool closed, IReadOnlySet<int> sentStages)
    {
        options.Validate();
        if (!options.Enabled || optedOut || replied || closed) return new(false, 0, "disabled_or_stopped");
        var age = nowUtc - lastActivityUtc;
        var stage = age >= TimeSpan.FromHours(options.SecondReminderHours) ? 2 : age >= TimeSpan.FromHours(options.FirstReminderHours) ? 1 : 0;
        return stage == 0 || sentStages.Contains(stage) ? new(false, stage, "not_due_or_duplicate") : new(true, stage, "due");
    }
}

public sealed class ConversationOperations(CrmDbContext db, NoResponsePolicyOptions _options, ZohoReplyDelivery? replies = null, ILogger<ConversationOperations>? log = null)
{
    public async Task<int> ProcessDueRemindersAsync(DateTime nowUtc, CancellationToken ct)
    {
        if (!_options.Enabled) return 0;
        var rows = await db.ZohoConversations.Include(x => x.Messages).Where(x => x.State == ConversationState.WaitingCustomer).ToListAsync(ct);
        var changed = 0;
        foreach (var row in rows)
        {
            var last = row.Messages.OrderByDescending(x => x.ReceivedAt).FirstOrDefault()?.ReceivedAt ?? row.UpdatedAt;
            var sent = await db.ReminderDeliveries.Where(x => x.ConversationId == row.Id).Select(x => x.Stage).ToListAsync(ct);
            var decision = NoResponsePolicy.Evaluate(_options, last, nowUtc, row.ReminderOptOut, false, row.State == ConversationState.Closed, sent.ToHashSet());
            if (!decision.Send) continue;
            var ledger = new ReminderDelivery { ConversationId = row.Id, Stage = decision.Stage, IdempotencyKey = $"{row.Id}:{decision.Stage}" };
            db.ReminderDeliveries.Add(ledger);
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException ex) { (log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ConversationOperations>.Instance).LogError(ex, "Reminder ledger persistence failed. ConversationId {ConversationId}", row.Id); continue; }
            var parent = row.Messages.OrderByDescending(x => x.ReceivedAt).FirstOrDefault()?.ZohoMessageId;
            if (replies is not null && parent is not null)
            {
                ledger.State = await replies.SendAsync(row.Id, null, parent, $"Reminder {decision.Stage}", "Following up on your request.", ct);
                await db.SaveChangesAsync(ct);
            }
            row.Version++; row.UpdatedAt = nowUtc; changed++;
        }
        if (changed > 0) await db.SaveChangesAsync(ct);
        return changed;
    }

    public async Task<bool> TransitionAsync(long id, ConversationState target, CancellationToken ct)
    {
        var conversation = await db.ZohoConversations.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (conversation is null) return false;
        if (conversation.State == target) return true;
        if (conversation.State is ConversationState.Closed or ConversationState.Approved) return false;
        conversation.State = target;
        conversation.Version++;
        conversation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public Task<bool> ApproveAsync(long id, CancellationToken ct) => TransitionAsync(id, ConversationState.Approved, ct);
    public Task<bool> RejectAsync(long id, CancellationToken ct) => TransitionAsync(id, ConversationState.ChangesRequested, ct);
    public Task<bool> RetryAsync(long id, CancellationToken ct) => TransitionAsync(id, ConversationState.CustomerReplied, ct);
    public Task<bool> ReconcileUncertainAsync(long id, CancellationToken ct) => TransitionAsync(id, ConversationState.WaitingHuman, ct);

    public async Task<bool> RetryDeliveryAsync(long id, CancellationToken ct)
    {
        var row = await db.ReplyDeliveries.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null || row.State != DeliveryState.Uncertain) return false;
        if (replies is null || string.IsNullOrWhiteSpace(row.ParentZohoMessageId)) return false;
        var state = await replies.SendAsync(row, ct);
        return state is DeliveryState.Sent or DeliveryState.Uncertain or DeliveryState.Failed;
    }

    public async Task<bool> ReconcileDeliveryAsync(long id, CancellationToken ct)
    {
        var row = await db.ReplyDeliveries.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row is null || row.State != DeliveryState.Uncertain) return false;
        if (replies is null || string.IsNullOrWhiteSpace(row.ParentZohoMessageId)) return false;
        var verified = await replies.ReconcileAsync(row, ct);
        return verified is not null;
    }
}
