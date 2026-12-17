using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShopifyCrm.Models;

#nullable disable
namespace ShopifyCrm.Migrations;


[DbContext(typeof(CrmDbContext))]
[Migration("20261211090000_MakeZohoConversationQuoteOptional")]
public partial class MakeZohoConversationQuoteOptional : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        // Keep this explicit: PostgreSQL must remove the existing constraint.
        m.Sql("ALTER TABLE \"ZohoConversations\" ALTER COLUMN \"QuoteRecordId\" DROP NOT NULL;");
    }

    protected override void Down(MigrationBuilder m)
    {
        // Do not make existing NULL rows invalid. Restore NOT NULL only when safe.
        m.Sql("""
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM \"ZohoConversations\" WHERE \"QuoteRecordId\" IS NULL) THEN
        ALTER TABLE \"ZohoConversations\" ALTER COLUMN \"QuoteRecordId\" SET NOT NULL;
    END IF;
END $$;
""");
    }
}
