namespace ShopifyCrm.Models;

// Independent from synced QuoteFileRecord: source replacement never removes generated artifacts.
public class QuoteMockup
{
    public long Id { get; set; }
    public long QuoteRecordId { get; set; }
    public QuoteRecord Quote { get; set; } = null!;
    public string State { get; set; } = "Pending";
    public long Revision { get; set; }
    public string Document { get; set; } = "{}";
    public string? ProductId { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<MockupArtifact> Artifacts { get; set; } = [];
}
public class MockupArtifact
{
    public long Id { get; set; }
    public long QuoteMockupId { get; set; }
    public string Key { get; set; } = "";
    public byte[] Png { get; set; } = [];
}
