using System.ComponentModel.DataAnnotations;

namespace ShopifyCrm.Models;

public enum QuoteStatus
{
    [Display(Name = "Mới đồng bộ")] NewlySynced = 0,
    [Display(Name = "Tiếp nhận xử lý")] Accepted = 1,
    [Display(Name = "Không xử lý")] NotProcessed = 2,
    [Display(Name = "Đang tạo mockup")] CreatingMockup = 3,
    [Display(Name = "Đã tạo product tương ứng")] ProductCreated = 4,
    [Display(Name = "Đã gửi email phản hồi")] ReplyEmailSent = 5,
    [Display(Name = "Tạo Mockup thất bại")] MockupFailed = 6,
    [Display(Name = "Tạo product thất bại")] ProductFailed = 7
}

// One configured store per database. Changing store requires a separate database.
public class QuoteRecord
{
    public const string ReplyRequoteKeyPrefix = "reply-message:";
    public bool IsReplyRequote => ExternalId == 0 && Object == "requote" && RequoteIdempotencyKey?.StartsWith(ReplyRequoteKeyPrefix, StringComparison.Ordinal) == true;

    public long Id { get; set; }
    public int ExternalId { get; set; }
    public string? Object { get; set; }
    public string? Type { get; set; }
    public int SubmissionNumber { get; set; }
    public int CustomiserId { get; set; }
    public int FormId { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? Design { get; set; }
    public string? AdClickIds { get; set; }
    public string? UtmParams { get; set; }
    public string RawPayload { get; set; } = "{}";
    [MaxLength(128)] public string? RequoteIdempotencyKey { get; set; }
    public DateTime FirstSyncedAt { get; set; }
    public DateTime LastSyncedAt { get; set; }
    public QuoteStatus Status { get; set; } = QuoteStatus.NewlySynced;
    public QuoteMockup? Mockup { get; set; }
    public List<QuoteResponseRecord> Responses { get; set; } = [];
    public List<QuoteFileRecord> Files { get; set; } = [];
    public List<QuoteStatusChange> History { get; set; } = [];
}
public class QuoteResponseRecord
{
    public long Id { get; set; }
    public long QuoteRecordId { get; set; }
    public int Position { get; set; }
    public string? FieldId { get; set; }
    public string? Label { get; set; }
    public string? InputType { get; set; }
    public string Value { get; set; } = "null";
}
public class QuoteFileRecord
{
    public long Id { get; set; }
    public long QuoteRecordId { get; set; }
    public int Position { get; set; }
    public string? FieldId { get; set; }
    public int FileIndex { get; set; }
    public string? Kind { get; set; }
    public string? OriginalFilename { get; set; }
    public string? Url { get; set; }
}
public class QuoteStatusChange
{
    public long Id { get; set; }
    public long QuoteRecordId { get; set; }
    public DateTime ChangedAt { get; set; }
    public QuoteStatus OldStatus { get; set; }
    public QuoteStatus NewStatus { get; set; }
    public string Actor { get; set; } = "";
    public string? Notes { get; set; }
}
public class QuoteSyncState
{
    public int Id { get; set; } = 1;
    public string Store { get; set; } = "";
    public DateTime? CompletedThrough { get; set; }
}
