using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

// Database locators are only accepted for a locally mapped re_design quote. The quote
// key binds the message; file membership, AI reference IDs, metadata and hash bind the bytes.
public static class QuoteImageSourceResolver
{
    public sealed record Image(byte[] Bytes, string ContentType);

    public static async Task<byte[]> ReadAsync(CrmDbContext db, long quoteId, string url, IQuoteSourcePort? publicSource, CancellationToken ct)
    {
        if (ReplyDbImage.IsInternal(url)) return (await ReadReplyAsync(db, quoteId, url, false, ct)).Bytes;
        if (!MockupPolicy.SafeUrl(url)) throw Failure("unsafe_url");
        return publicSource is null ? await SourcePreprocessor.DownloadPublicAsync(url, ct) : await publicSource.DownloadAsync(url, ct);
    }

    public static async Task<Image> ReadReplyAsync(CrmDbContext db, long quoteId, string url, bool displayOnly, CancellationToken ct)
    {
        if (!ReplyDbImage.TryParse(url, out var reference) || reference == null)
            throw Failure("invalid_reply_image_locator");
        var quote = await db.Quotes.AsNoTracking().Include(q => q.Files).SingleOrDefaultAsync(q => q.Id == quoteId, ct);
        if (quote == null || !ReplyDbImage.IsMappedQuote(quote) ||
            !ReplyDbImage.TryMessageId(quote.RequoteIdempotencyKey, out var messageId) ||
            !quote.Files.Any(f => f.Url == url && ReplyDbImage.Eligible(f)) ||
            (!displayOnly && !MockupPolicy.Sources(quote).Any(f => f.Url == url)))
            throw Failure("reply_image_not_owned");
        var analysis = await db.AiAnalyses.AsNoTracking().Where(x => x.MessageId == messageId && x.Intent == "CREATE_MOCKUP")
            .Select(x => x.ImageReferences).SingleOrDefaultAsync(ct);
        if (!ReferenceAllowed(analysis, reference.Id)) throw Failure("reply_image_not_verified");

        // Bound the stored length before selecting Content; still check length, hash and format on the retrieved bytes.
        var row = await db.ZohoReplyImages.AsNoTracking()
            .Where(i => i.Id == reference.Id && i.MessageId == messageId && i.Size > 0 && i.Size <= SourceConverter.MaxInputBytes)
            .Select(i => new { i.Content, i.ContentType, i.FileName, i.Size, i.Sha256 }).SingleOrDefaultAsync(ct);
        if (row == null) throw Failure("reply_image_missing");
        if (row.Content.LongLength != row.Size || row.Content.LongLength > SourceConverter.MaxInputBytes)
            throw Failure("reply_image_size_mismatch");
        if (!string.Equals(row.Sha256, reference.Sha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(row.Content)), reference.Sha256, StringComparison.OrdinalIgnoreCase))
            throw Failure("reply_image_hash_mismatch");

        // Old stored Zoho attachments may have a generic MIME even when the bytes are
        // genuine supported artwork. Infer only from the unchanged, hash-verified binary.
        // Specific conflicting types, unsupported signatures and filename mismatches fail.
        var actualFormat = SourceConverter.Sniff(row.Content, null);
        var mime = ReplyDbImage.NormalizeRasterMime(row.ContentType, actualFormat);
        var ext = ReplyDbImage.ExtensionForMime(mime);
        if (ext == null) throw Failure("reply_image_invalid_mime");
        if (ext != ReplyDbImage.RasterExtension(reference.Filename) || "." + actualFormat != ext)
            throw Failure("reply_image_format_mismatch");
        // The stored original stays immutable. UI previews of non-web-safe formats
        // are PNG only, never raw SVG or other active markup.
        if (displayOnly && actualFormat is not ("png" or "jpg" or "webp"))
            return new(SourcePreprocessor.Prepare(row.Content, actualFormat).Png, "image/png");
        return new(row.Content, SourceImageFormats.MimeFor(actualFormat)!);
    }

    // Only reopen an old integrity review if at least one generic-MIME file now
    // passes the entire existing private DB reader. Do not change bytes/hash/metadata.
    public static async Task<bool> HasRecoverableGenericMimeSourceAsync(CrmDbContext db, QuoteRecord quote, CancellationToken ct)
    {
        if (!ReplyDbImage.IsMappedQuote(quote) || !ReplyDbImage.TryMessageId(quote.RequoteIdempotencyKey, out var messageId))
            return false;
        foreach (var file in MockupPolicy.Sources(quote))
        {
            if (!ReplyDbImage.TryParse(file.Url, out var locator) || locator == null) continue;
            var mime = await db.ZohoReplyImages.AsNoTracking()
                .Where(i => i.Id == locator.Id && i.MessageId == messageId)
                .Select(i => i.ContentType).SingleOrDefaultAsync(ct);
            if (mime == null || !ReplyDbImage.IsGenericMime(mime)) continue;
            try
            {
                _ = await ReadReplyAsync(db, quote.Id, file.Url!, false, ct);
                return true;
            }
            catch (MockupDiagnosticException) { /* Still invalid, check any other verified candidate. */ }
        }
        return false;
    }

    public sealed record PreparedSource(string Url, SourcePreprocessor.Result Source);

    // A candidate may fail local validation without invalidating other verified images.
    // Database/timeout/cancellation and unexpected failures still propagate; no HTTP fallback.
    public static async Task<List<PreparedSource>> PrepareReplyCandidatesAsync(CrmDbContext db, long quoteId,
        IReadOnlyList<QuoteFileRecord> candidates, Action<string> setStep, Action<MockupDiagnosticException> rejected, CancellationToken ct)
    {
        var prepared = new List<PreparedSource>();
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                setStep("source-download");
                var image = await ReadReplyAsync(db, quoteId, candidate.Url!, false, ct);
                setStep("source-prepare");
                prepared.Add(new(candidate.Url!, SourcePreprocessor.Prepare(image.Bytes, SourceImageFormats.FromMime(image.ContentType))));
            }
            catch (MockupDiagnosticException ex) when (ex.Step is "source-download" or "source-prepare")
            {
                rejected(ex);
            }
        }
        return prepared;
    }

    private static bool ReferenceAllowed(string? serializedRefs, long id)
    {
        if (serializedRefs == null) return false;
        try
        {
            var ids = JsonSerializer.Deserialize<string[]>(serializedRefs);
            return ids?.Contains(id.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal) == true;
        }
        catch (JsonException) { return false; }
    }

    public static async Task<bool> RequiresTextLogoAsync(CrmDbContext db, long quoteId, CancellationToken ct)
    {
        var quote = await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == quoteId, ct);
        if (!ReplyDbImage.IsMappedQuote(quote) || !ReplyDbImage.TryMessageId(quote.RequoteIdempotencyKey, out var messageId)) return false;
        var analysis = await db.AiAnalyses.AsNoTracking().SingleAsync(a => a.MessageId == messageId, ct);
        return ReplyMockupPolicy.HasFontChange(analysis.AnalyzedContent ?? "") || ReplyMockupPolicy.HasFontChange(analysis.RequestedChanges);
    }

    private static MockupDiagnosticException Failure(string code) => new("source-download", "source", code);
}
