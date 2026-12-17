using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShopifyCrm.Models;

namespace ShopifyCrm.Migrations;

[DbContext(typeof(CrmDbContext))]
[Migration("20261217000000_AddReplyAnalysisWorkIndex")]
public sealed class AddReplyAnalysisWorkIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.CreateIndex(
        name: "IX_ZohoConversationMessages_State", table: "ZohoConversationMessages", column: "State", filter: "\"State\" = 4");

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropIndex(
        name: "IX_ZohoConversationMessages_State", table: "ZohoConversationMessages");
}
