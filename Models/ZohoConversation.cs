using System.ComponentModel.DataAnnotations;

namespace ShopifyCrm.Models;

public enum ConversationState { WaitingCustomer, CustomerReplied, Analyzing, WaitingHuman, MockupQueued, MockupGenerating, WaitingCustomerReview, ChangesRequested, Approved, Closed, NoResponse, Failed }
public enum DeliveryState { Sent, Sending, Uncertain, Failed }
public enum InboundMessageState { Pending, Processing, Processed, Failed, ReplyAnalysisPending = 4, ReplyAnalysisCompleted = 5 }

public sealed class ZohoConversation
{
    public long Id { get; set; }
    [MaxLength(160)] public string ThreadId { get; set; } = "";
    public long? QuoteRecordId { get; set; }
    public QuoteRecord? Quote { get; set; }
    public ConversationState State { get; set; } = ConversationState.WaitingCustomer;
    public long Version { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public bool ReminderOptOut { get; set; }
    public List<ZohoConversationMessage> Messages { get; set; } = [];
    public List<MockupRevision> Revisions { get; set; } = [];
}
public sealed class ZohoConversationMessage
{
    public long Id { get; set; }
    public long ConversationId { get; set; }
    public ZohoConversation Conversation { get; set; } = null!;
    [MaxLength(200)] public string ZohoMessageId { get; set; } = "";
    [MaxLength(100)] public string? FolderId { get; set; }
    [MaxLength(200)] public string? InReplyTo { get; set; }
    [MaxLength(200)] public string? References { get; set; }
    [MaxLength(160)] public string? ConversationToken { get; set; }
    [MaxLength(512)] public string? Subject { get; set; }
    [MaxLength(320)] public string? Sender { get; set; }
    [MaxLength(40)] public string? ProviderStatus2 { get; set; }
    public bool IsProviderReply { get; set; }
    public bool IsInbound { get; set; }
    [MaxLength(262_144)] public string Body { get; set; } = "";
    public InboundMessageState State { get; set; } = InboundMessageState.Pending;
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    public List<ZohoAttachment> Attachments { get; set; } = [];
    public List<ZohoReplyImageRecord> ReplyImages { get; set; } = [];
    public AiAnalysis? Analysis { get; set; }
}
public sealed class ZohoAttachment
{
    public long Id { get; set; }
    public long MessageId { get; set; }
    public ZohoConversationMessage Message { get; set; } = null!;
    [MaxLength(255)] public string FileName { get; set; } = "";
    [MaxLength(120)] public string ContentType { get; set; } = "";
    public long Size { get; set; }
    [MaxLength(64)] public string Sha256 { get; set; } = "";
    public string StoredPath { get; set; } = "";
    public bool Rejected { get; set; }
}
public sealed class ZohoReplyImageRecord
{
    public long Id { get; set; }
    public long MessageId { get; set; }
    public ZohoConversationMessage Message { get; set; } = null!;
    [MaxLength(200)] public string ZohoMessageId { get; set; } = "";
    [MaxLength(160)] public string FolderId { get; set; } = "";
    [MaxLength(16)] public string Kind { get; set; } = "";
    [MaxLength(200)] public string? AttachmentId { get; set; }
    [MaxLength(512)] public string? ContentId { get; set; }
    [MaxLength(255)] public string FileName { get; set; } = "";
    [MaxLength(120)] public string ContentType { get; set; } = "";
    public byte[] Content { get; set; } = [];
    public long Size { get; set; }
    [MaxLength(64)] public string Sha256 { get; set; } = "";
}
public sealed class AiAnalysis
{
    public long Id { get; set; }
    public long MessageId { get; set; }
    [MaxLength(40)] public string Intent { get; set; } = "unclear";
    public decimal Confidence { get; set; }
    public string CustomerRequest { get; set; } = "";
    public string RequestedChanges { get; set; } = "";
    public string ImageReferences { get; set; } = "[]";
    public bool NeedsHumanReview { get; set; }
    public string Reason { get; set; } = "";
    // Bounded current inbound body sent to analysis; nullable for legacy rows. Never provider payload/thread.
    [MaxLength(4096)] public string? AnalyzedContent { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
public sealed class MockupRevision
{
    public long Id { get; set; }
    public long ConversationId { get; set; }
    public long SourceMessageId { get; set; }
    public ZohoConversationMessage SourceMessage { get; set; } = null!;
    public long? SourceAttachmentId { get; set; }
    [MaxLength(512)] public string? SourceAttachmentPath { get; set; }
    [MaxLength(64)] public string? SourceAttachmentHash { get; set; }
    public long QuoteRecordId { get; set; }
    public QuoteRecord Quote { get; set; } = null!;
    public string RequestedChanges { get; set; } = "";
    [MaxLength(64)] public string PromptHash { get; set; } = "";
    public string State { get; set; } = "Queued";
    [MaxLength(128)] public string? ProductId { get; set; }
    [MaxLength(1024)] public string? ProductUrl { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
public sealed class ReplyDelivery
{
    public long Id { get; set; }
    public long ConversationId { get; set; }
    public long? SourceMessageId { get; set; }
    public DeliveryState State { get; set; } = DeliveryState.Sending;
    [MaxLength(80)] public string IdempotencyKey { get; set; } = "";
    public string? ZohoMessageId { get; set; }
    [MaxLength(262144)] public string ParentZohoMessageId { get; set; } = "";
    [MaxLength(256)] public string Subject { get; set; } = "";
    [MaxLength(320)] public string? RecipientEmail { get; set; }
    public string Body { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
public sealed class ReminderDelivery
{
    public long Id { get; set; }
    public long ConversationId { get; set; }
    public int Stage { get; set; }
    public DeliveryState State { get; set; } = DeliveryState.Sending;
    [MaxLength(80)] public string IdempotencyKey { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
