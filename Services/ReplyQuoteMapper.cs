using System.Globalization;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;

// Map exactly the existing vendor JSON shape, but keep local identity, reply references,
// and the original validated image bytes. No lookup of an earlier quote.
public static class ReplyQuoteMapper
{
    public const string DefaultSize = "20 in (from $200 – $300)";
    public const string AttachmentFieldId = "7a674c86-814e-4892-a9e0-665b14d11563";

    public static async Task<QuoteRecord> BuildAsync(CrmDbContext db, ZohoConversationMessage message, string key,
        string changes, IReadOnlyList<ReplyReferenceImage> references, bool referenceImagesIncomplete, CancellationToken ct)
    {
        if (!ReplyDbImage.TryMessageId(key, out var messageId) || messageId != message.Id)
            throw new InvalidDataException("Reply quote key does not identify the message.");
        if (!ReplyMockupPolicy.ValidReferences(references)) throw new InvalidDataException("Invalid reply reference IDs.");
        var ids = references.Select(r => r.Id).ToArray();
        var rows = await db.ZohoReplyImages.AsNoTracking().Where(r => r.MessageId == messageId && ids.Contains(r.Id))
            .Select(r => new { r.Id, r.FileName, r.ContentType, r.Sha256, r.Size }).ToListAsync(ct);
        var matched = references.Select(r => (Reference: r, Row: rows.SingleOrDefault(i => i.Id == r.Id &&
            string.Equals(i.Sha256, r.Sha256, StringComparison.OrdinalIgnoreCase)))).ToArray();
        var incomplete = referenceImagesIncomplete || matched.Any(m => m.Row == null ||
            m.Row.Size <= 0 || m.Row.Size > SourceConverter.MaxInputBytes || ReplyDbImage.ExtensionForMime(m.Row.ContentType) == null);
        var files = new JArray();
        foreach (var item in matched)
        {
            if (item.Row is not { } row) continue;
            var ext = ReplyDbImage.ExtensionForMime(row.ContentType);
            var filename = ReplyDbImage.SafeFilename(row.FileName, "reply-image-" + row.Id.ToString(CultureInfo.InvariantCulture) + (ext ?? ""));
            var locatorName = Path.GetExtension(filename).Length == 0 && ext != null ? filename + ext : filename;
            if (locatorName.Length > 255) locatorName = "reply-image-" + row.Id.ToString(CultureInfo.InvariantCulture) + (ext ?? "");
            var locator = new ReplyDbImage(row.Id, locatorName, item.Reference.Sha256, incomplete);
            files.Add(new JObject
            {
                ["url"] = locator.Url, ["kind"] = "customer_upload", ["field_id"] = AttachmentFieldId,
                ["file_index"] = files.Count, ["original_filename"] = filename
            });
        }

        var (first, last, email) = Sender(message.Sender);
        static JObject Response(string label, string value, string fieldId, string inputType) => new()
        {
            ["label"] = label, ["value"] = value, ["field_id"] = fieldId, ["input_type"] = inputType
        };
        var responses = new JArray
        {
            Response("First Name", first, "01b43f95-4517-4198-96fe-358ca8114e0d", "text"),
            Response("Last Name", last, "67588ceb-47b0-4063-9f81-7fd553ede413", "text"),
            Response("Email", email, "026d0692-aed9-4388-9183-60d631ecd3df", "email"),
            Response("Phone", "", "7ae00c6a-5b97-4b20-ba9b-900567ad3e86", "tel"),
            Response("Preferred size & price range", DefaultSize, "3e64a45a-3ff6-42d7-b10a-be44213329e6", "select"),
            Response("Budget (optional)", "", "e584d654-98d8-4626-bfed-a20620f095a4", "select"),
            Response("Tell us about your sign", changes, "46a68a1c-4f6e-433e-a4cc-a09dc442fa9e", "textarea")
        };
        var now = DateTime.UtcNow;
        var payload = new JObject
        {
            ["id"] = 0, ["type"] = "re_design", ["files"] = files, ["design"] = JValue.CreateNull(),
            ["object"] = "requote", ["form_id"] = 0, ["responses"] = responses,
            ["created_at"] = now.ToString("O", CultureInfo.InvariantCulture), ["utm_params"] = new JObject(),
            ["ad_click_ids"] = new JObject(), ["customiser_id"] = 0, ["submission_number"] = 0
        };
        return QuoteMapping.ParseReply(payload, now, key);
    }

    // Only use the provider sender. No inferred name from an email local part.
    public static (string First, string Last, string Email) Sender(string? sender)
    {
        if (string.IsNullOrWhiteSpace(sender) || sender.Any(char.IsControl) || !MailAddress.TryCreate(sender, out var address))
            return ("", "", "");
        var parts = address.DisplayName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return (parts.Length > 0 ? parts[0] : "", parts.Length > 1 ? string.Join(" ", parts.Skip(1)) : "", address.Address);
    }
}
