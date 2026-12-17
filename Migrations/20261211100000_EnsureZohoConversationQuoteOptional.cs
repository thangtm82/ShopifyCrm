using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShopifyCrm.Migrations;

[Migration("20261211100000_EnsureZohoConversationQuoteOptional")]
public partial class EnsureZohoConversationQuoteOptional : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // PostgreSQL DROP NOT NULL is idempotent, so this repairs databases that recorded the prior migration.
        migrationBuilder.Sql("ALTER TABLE \"ZohoConversations\" ALTER COLUMN \"QuoteRecordId\" DROP NOT NULL;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Preserve existing NULL rows; restore NOT NULL only when no NULL value would be rejected.
        migrationBuilder.Sql("""
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM "ZohoConversations" WHERE "QuoteRecordId" IS NULL) THEN
        ALTER TABLE "ZohoConversations" ALTER COLUMN "QuoteRecordId" SET NOT NULL;
    END IF;
END $$;
""");
    }
}
