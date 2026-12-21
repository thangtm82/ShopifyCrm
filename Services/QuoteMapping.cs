using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ShopifyCrm.Models;

namespace ShopifyCrm.Services;
public static class QuoteMapping
{
    static string? Text(JObject o, string key)
    {
        var t = o[key];
        if (t == null || t.Type == JTokenType.Null) return null;
        if (t.Type != JTokenType.String) throw new InvalidDataException($"Invalid {key}.");
        return (string?)t;
    }
    // Source DTO declares string metadata but no vendor optionality contract. Fail closed:
    // require every child metadata key with a non-null string (empty string allowed).
    static string ChildText(JObject o, string key) => o[key]?.Type == JTokenType.String
        ? o.Value<string>(key)! : throw new InvalidDataException($"Missing or invalid child {key}.");
    static int Number(JObject o, string key)
    {
        if (o[key]?.Type != JTokenType.Integer) throw new InvalidDataException($"Missing or invalid {key}.");
        return o.Value<int>(key);
    }
    static JArray Array(JObject o, string key) => o[key] as JArray ?? throw new InvalidDataException($"Missing or invalid {key}.");
    static string? Json(JObject o, string key) => o[key]?.ToString(Formatting.None);
    public static QuoteRecord Parse(JObject o, DateTime now) => ParseCore(o, now, false);

    // Only the locally constructed reply mapping may use ExternalId=0. Vendor sync remains strict.
    internal static QuoteRecord ParseReply(JObject o, DateTime now, string key)
    {
        if (Number(o, "id") != 0 || Text(o, "type") != "re_design" || Text(o, "object") != "requote" ||
            Number(o, "form_id") != 0 || Number(o, "customiser_id") != 0 || Number(o, "submission_number") != 0 ||
            !ReplyDbImage.TryMessageId(key, out _))
            throw new InvalidDataException("Invalid local reply quote identity.");
        var quote = ParseCore(o, now, true);
        quote.RequoteIdempotencyKey = key;
        return quote;
    }

    private static QuoteRecord ParseCore(JObject o, DateTime now, bool localReply)
    {
        var id = Number(o, "id");
        var created = Text(o, "created_at");
        // Reject ambiguous timezone rather than interpreting API data in host local time.
        if ((localReply ? id != 0 : id <= 0) || created == null || !System.Text.RegularExpressions.Regex.IsMatch(created, @"(Z|[+-]\d{2}:\d{2})$") ||
            !DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new InvalidDataException("Invalid quote identity/timestamp.");
        var q = new QuoteRecord { ExternalId = id, Object = Text(o, "object"), Type = Text(o, "type"),
            SubmissionNumber = Number(o, "submission_number"), CustomiserId = Number(o, "customiser_id"), FormId = Number(o, "form_id"),
            CreatedAt = date.UtcDateTime, Design = Json(o, "design"), AdClickIds = Json(o, "ad_click_ids"), UtmParams = Json(o, "utm_params"),
            RawPayload = o.ToString(Formatting.None), FirstSyncedAt = now, LastSyncedAt = now };
        foreach (var t in Array(o, "responses"))
        {
            if (t is not JObject r || r.Property("value") == null) throw new InvalidDataException("Invalid quote response.");
            q.Responses.Add(new() { Position = q.Responses.Count, FieldId = ChildText(r, "field_id"), Label = ChildText(r, "label"), InputType = ChildText(r, "input_type"), Value = r["value"]!.ToString(Formatting.None) });
        }
        foreach (var t in Array(o, "files"))
        {
            if (t is not JObject f) throw new InvalidDataException("Invalid quote file.");
            q.Files.Add(new() { Position = q.Files.Count, FieldId = ChildText(f, "field_id"), FileIndex = Number(f, "file_index"), Kind = ChildText(f, "kind"), OriginalFilename = ChildText(f, "original_filename"), Url = ChildText(f, "url") });
        }
        return q;
    }
    public static void Apply(QuoteRecord target, QuoteRecord incoming)
    {
        // Missing optional properties preserve previous values; explicit JSON null clears them.
        var raw = JObject.Parse(incoming.RawPayload);
        if (raw.Property("object") != null) target.Object = incoming.Object;
        if (raw.Property("type") != null) target.Type = incoming.Type;
        target.SubmissionNumber = incoming.SubmissionNumber; target.CustomiserId = incoming.CustomiserId; target.FormId = incoming.FormId;
        target.CreatedAt = incoming.CreatedAt;
        if (raw.Property("design") != null) target.Design = incoming.Design;
        if (raw.Property("ad_click_ids") != null) target.AdClickIds = incoming.AdClickIds;
        if (raw.Property("utm_params") != null) target.UtmParams = incoming.UtmParams;
        target.RawPayload = incoming.RawPayload; target.LastSyncedAt = incoming.LastSyncedAt;
        target.Responses = incoming.Responses; target.Files = incoming.Files;
        // Local status, history and first-sync timestamp deliberately untouched.
    }
}
