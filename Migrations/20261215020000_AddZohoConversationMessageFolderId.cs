using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShopifyCrm.Models;

#nullable disable
namespace ShopifyCrm.Migrations;

[DbContext(typeof(CrmDbContext))]
[Migration("20261215020000_AddZohoConversationMessageFolderId")]
public partial class AddZohoConversationMessageFolderId : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "FolderId",
            table: "ZohoConversationMessages",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "FolderId",
            table: "ZohoConversationMessages");
    }
}
