using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShopifyCrm.Models;

#nullable disable

namespace ShopifyCrm.Migrations;


[DbContext(typeof(CrmDbContext))]
[Migration("20261213010000_AddMockupRevisionProduct")]
public partial class AddMockupRevisionProduct : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "ProductId", table: "MockupRevisions", type: "character varying(128)", maxLength: 128, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ProductUrl", table: "MockupRevisions", type: "character varying(1024)", maxLength: 1024, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ProductId", table: "MockupRevisions");
        migrationBuilder.DropColumn(name: "ProductUrl", table: "MockupRevisions");
    }
}
