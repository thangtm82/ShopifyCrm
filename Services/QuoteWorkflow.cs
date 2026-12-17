using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

public static class QuoteWorkflow
{
    public static void Change(QuoteRecord quote, QuoteStatus status, string reason, string actor = "Mockup worker")
    {
        if (quote.Status == status) return;
        quote.History.Add(new QuoteStatusChange { OldStatus = quote.Status, NewStatus = status,
            ChangedAt = DateTime.UtcNow, Actor = actor, Notes = reason });
        quote.Status = status;
    }
    public static void OnNewWithoutImage(QuoteRecord quote)
    {
        // Unsupported/unsafe image metadata is not evidence that no image exists.
        if (!quote.Files.Any(MockupPolicy.ImageCandidate))
            Change(quote, QuoteStatus.Accepted, "No image attachment; awaiting processing.");
    }
    public static bool AllImagesReady(MockupDocument document) => document.Failure == null && MockupPolicy.HasTwoImagePlan(document.Plan)
        && document.Attempts != null && document.Attempts.All(x => x != null && x.Image is 1 or 2) && Enumerable.Range(1, MockupPolicy.ImageCount).All(i => document.Attempts.Any(x => x != null && x.Image == i && MockupPolicy.Usable(x)));

    // Row lock matches controller's status-edit serialization. Caller saves/commits before paid generation.
    public static async Task ChangeAsync(CrmDbContext db, long quoteId, QuoteStatus status, string reason, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var quote = await db.Quotes.FromSqlInterpolated($"SELECT * FROM \"Quotes\" WHERE \"Id\" = {quoteId} FOR UPDATE").SingleAsync(ct);
        Change(quote, status, reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
