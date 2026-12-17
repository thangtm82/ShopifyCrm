using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShopifyCrm.Models;

#nullable disable

namespace ShopifyCrm.Migrations;

[DbContext(typeof(CrmDbContext))]
[Migration("20261214020000_AddQuoteMockupProductId")]

public partial class AddQuoteMockupProductId : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddColumn<string>(
        name: "ProductId", table: "QuoteMockups", type: "text", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropColumn(
        name: "ProductId", table: "QuoteMockups");
}
