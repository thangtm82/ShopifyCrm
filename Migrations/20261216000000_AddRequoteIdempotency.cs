using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShopifyCrm.Models;
#nullable disable
namespace ShopifyCrm.Migrations;

[DbContext(typeof(CrmDbContext))]
[Migration("20261216000000_AddRequoteIdempotency")]
public partial class AddRequoteIdempotency : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.DropIndex("IX_Quotes_ExternalId", "Quotes");
        m.CreateIndex("IX_Quotes_ExternalId", "Quotes", "ExternalId", unique: true, filter: "\"ExternalId\" <> 0");
        m.AddColumn<string>("RequoteIdempotencyKey", "Quotes", maxLength: 128, nullable: true);
        m.CreateIndex("IX_Quotes_RequoteIdempotencyKey", "Quotes", "RequoteIdempotencyKey", unique: true, filter: "\"RequoteIdempotencyKey\" IS NOT NULL");
    }
    protected override void Down(MigrationBuilder m)
    {
        m.DropIndex("IX_Quotes_RequoteIdempotencyKey", "Quotes");
        m.DropColumn("RequoteIdempotencyKey", "Quotes");
        m.DropIndex("IX_Quotes_ExternalId", "Quotes");
        m.CreateIndex("IX_Quotes_ExternalId", "Quotes", "ExternalId", unique: true);
    }
}
