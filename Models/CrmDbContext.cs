using Microsoft.EntityFrameworkCore;

namespace ShopifyCrm.Models;
public class CrmDbContext(DbContextOptions<CrmDbContext> options) : DbContext(options)
{
    public ShopifyCrm.Services.QuoteSyncSession SyncSession { get; } = new();
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.AddInterceptors(SyncSession);
    public DbSet<QuoteMockup> QuoteMockups => Set<QuoteMockup>();
    public DbSet<MockupArtifact> MockupArtifacts => Set<MockupArtifact>();
    public DbSet<QuoteRecord> Quotes => Set<QuoteRecord>();
    public DbSet<QuoteSyncState> QuoteSyncStates => Set<QuoteSyncState>();
    public DbSet<ZohoConversation> ZohoConversations => Set<ZohoConversation>();
    public DbSet<ZohoConversationMessage> ZohoConversationMessages => Set<ZohoConversationMessage>();
    public DbSet<ZohoAttachment> ZohoAttachments => Set<ZohoAttachment>();
    public DbSet<ZohoReplyImageRecord> ZohoReplyImages => Set<ZohoReplyImageRecord>();
    public DbSet<AiAnalysis> AiAnalyses => Set<AiAnalysis>();
    public DbSet<MockupRevision> MockupRevisions => Set<MockupRevision>();
    public DbSet<ReplyDelivery> ReplyDeliveries => Set<ReplyDelivery>();
    public DbSet<ReminderDelivery> ReminderDeliveries => Set<ReminderDelivery>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        var mockup = b.Entity<QuoteMockup>();
        mockup.HasIndex(x => x.QuoteRecordId).IsUnique();
        mockup.Property(x => x.Revision).IsConcurrencyToken();
        mockup.Property(x => x.Document).HasColumnType("jsonb");
        mockup.HasOne(x => x.Quote).WithOne(x => x.Mockup).HasForeignKey<QuoteMockup>(x => x.QuoteRecordId).OnDelete(DeleteBehavior.Cascade);
        mockup.HasMany(x => x.Artifacts).WithOne().HasForeignKey(x => x.QuoteMockupId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<MockupArtifact>().HasIndex(x => new { x.QuoteMockupId, x.Key }).IsUnique();
        var q = b.Entity<QuoteRecord>();
        q.HasIndex(x => x.ExternalId).IsUnique().HasFilter("\"ExternalId\" <> 0");
        q.HasIndex(x => x.RequoteIdempotencyKey).IsUnique().HasFilter("\"RequoteIdempotencyKey\" IS NOT NULL");
        q.HasIndex(x => new { x.CreatedAt, x.Id });
        q.Property(x => x.Status).HasConversion<string>();
        q.Property(x => x.Design).HasColumnType("jsonb");
        q.Property(x => x.AdClickIds).HasColumnType("jsonb");
        q.Property(x => x.UtmParams).HasColumnType("jsonb");
        q.Property(x => x.RawPayload).HasColumnType("jsonb");
        q.HasMany(x => x.Responses).WithOne().HasForeignKey(x => x.QuoteRecordId).OnDelete(DeleteBehavior.Cascade);
        q.HasMany(x => x.Files).WithOne().HasForeignKey(x => x.QuoteRecordId).OnDelete(DeleteBehavior.Cascade);
        q.HasMany(x => x.History).WithOne().HasForeignKey(x => x.QuoteRecordId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<QuoteResponseRecord>().Property(x => x.Value).HasColumnType("jsonb");
        b.Entity<QuoteResponseRecord>().HasIndex(x => new { x.QuoteRecordId, x.Position }).IsUnique();
        b.Entity<QuoteFileRecord>().HasIndex(x => new { x.QuoteRecordId, x.Position }).IsUnique();
        b.Entity<QuoteStatusChange>().Property(x => x.OldStatus).HasConversion<string>();
        b.Entity<QuoteStatusChange>().Property(x => x.NewStatus).HasConversion<string>();
        b.Entity<QuoteStatusChange>().Property(x => x.Actor).HasMaxLength(200);
        b.Entity<QuoteStatusChange>().Property(x => x.Notes).HasMaxLength(2000);
        b.Entity<QuoteSyncState>().ToTable(t => t.HasCheckConstraint("CK_Sync_Singleton", "\"Id\" = 1"));
        var c = b.Entity<ZohoConversation>();
        c.HasIndex(x => x.ThreadId).IsUnique();
        c.Property(x => x.State).HasConversion<string>();
        c.HasOne(x => x.Quote).WithMany().HasForeignKey(x => x.QuoteRecordId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ZohoConversationMessage>().HasIndex(x => x.ZohoMessageId).IsUnique();
        b.Entity<ZohoConversationMessage>().HasIndex(x => x.State).HasFilter("\"State\" = 4");
        b.Entity<ZohoConversationMessage>().HasOne(x => x.Conversation).WithMany(x => x.Messages).HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ZohoConversationMessage>().HasOne(x => x.Analysis).WithOne().HasForeignKey<AiAnalysis>(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ZohoAttachment>().HasOne(x => x.Message).WithMany(x => x.Attachments).HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ZohoAttachment>().HasIndex(x => new { x.MessageId, x.FileName }).IsUnique();
        b.Entity<ZohoReplyImageRecord>().HasOne(x => x.Message).WithMany(x => x.ReplyImages).HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ZohoReplyImageRecord>().HasIndex(x => new { x.ZohoMessageId, x.Kind, x.AttachmentId, x.ContentId }).IsUnique();
        b.Entity<MockupRevision>().HasOne(x => x.SourceMessage).WithMany().HasForeignKey(x => x.SourceMessageId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MockupRevision>().HasOne(x => x.Quote).WithMany().HasForeignKey(x => x.QuoteRecordId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MockupRevision>().HasIndex(x => new { x.ConversationId, x.SourceMessageId });
        b.Entity<ReplyDelivery>().HasIndex(x => x.IdempotencyKey).IsUnique();
        b.Entity<ReplyDelivery>().Property(x => x.State).HasConversion<string>();
        b.Entity<ReminderDelivery>().HasIndex(x => x.IdempotencyKey).IsUnique();
        b.Entity<ReminderDelivery>().HasIndex(x => new { x.ConversationId, x.Stage }).IsUnique();
        b.Entity<ReminderDelivery>().Property(x => x.State).HasConversion<string>();
    }
}
