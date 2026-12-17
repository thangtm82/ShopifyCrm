using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public sealed record ZohoReplyReadback(
    int MessageCount, int MessagesWithId, int MessagesWithFolder, int MessagesWithContent,
    int ImageCount, int ImagesWithMetadata, long ImageBytes);

public sealed class ZohoReplyReadbackService(IDbContextFactory<CrmDbContext> factory)
{
    public async Task<ZohoReplyReadback> ReadAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var messages = await db.ZohoConversationMessages.AsNoTracking()
            .Select(x => new { x.ZohoMessageId, x.FolderId, x.Body }).ToListAsync(ct);
        var images = await db.ZohoReplyImages.AsNoTracking()
            .Select(x => new { x.ZohoMessageId, x.Kind, x.AttachmentId, x.ContentId, x.ContentType, x.Size }).ToListAsync(ct);
        return new(
            messages.Count,
            messages.Count(x => !string.IsNullOrWhiteSpace(x.ZohoMessageId)),
            messages.Count(x => !string.IsNullOrWhiteSpace(x.FolderId)),
            messages.Count(x => !string.IsNullOrEmpty(x.Body)),
            images.Count,
            images.Count(x => !string.IsNullOrWhiteSpace(x.ZohoMessageId) && !string.IsNullOrWhiteSpace(x.Kind) &&
                (!string.IsNullOrWhiteSpace(x.AttachmentId) || !string.IsNullOrWhiteSpace(x.ContentId)) &&
                !string.IsNullOrWhiteSpace(x.ContentType)),
            images.Sum(x => x.Size));
    }
}