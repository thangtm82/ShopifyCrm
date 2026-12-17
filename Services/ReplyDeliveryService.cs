using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public interface IReplyDelivery
{
    Task<bool> DeliverAsync(long conversationId, long? sourceMessageId, string replyTo, string subject, string body, CancellationToken ct);
}
public sealed class ReplyDeliveryService(CrmDbContext db, IZohoReadClient zoho) : IReplyDelivery
{
    public async Task<bool> DeliverAsync(long conversationId, long? sourceMessageId, string replyTo, string subject, string body, CancellationToken ct)
    {
        var key = $"{conversationId}:{sourceMessageId}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body))).ToLowerInvariant()}";
        var delivery = await db.ReplyDeliveries.SingleOrDefaultAsync(x => x.IdempotencyKey == key, ct);
        if (delivery?.State == DeliveryState.Sent) return true;
        if (delivery is null)
        {
            delivery = new ReplyDelivery { ConversationId = conversationId, SourceMessageId = sourceMessageId, ParentZohoMessageId = replyTo, Subject = subject, RecipientEmail = null, Body = body, IdempotencyKey = key, State = DeliveryState.Sending };
            db.ReplyDeliveries.Add(delivery);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { delivery = await db.ReplyDeliveries.SingleAsync(x => x.IdempotencyKey == key, ct); if (delivery.State == DeliveryState.Sent) return true; }
        }
        var result = await zoho.ReplyAsync(replyTo, subject, body, ct);
        if (result.Success)
        {
            delivery.State = DeliveryState.Sent; delivery.ZohoMessageId = replyTo; delivery.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct); return true;
        }
        delivery.State = DeliveryState.Uncertain; delivery.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct); return false;
    }
}
