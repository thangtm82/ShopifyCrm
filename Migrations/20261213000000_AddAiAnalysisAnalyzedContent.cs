using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShopifyCrm.Models;

#nullable disable

namespace ShopifyCrm.Migrations;


[DbContext(typeof(CrmDbContext))]
[Migration("20261213000000_AddAiAnalysisAnalyzedContent")]
public partial class AddAiAnalysisAnalyzedContent : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.AddColumn<string>(
        name: "AnalyzedContent", table: "AiAnalyses", type: "character varying(4096)", maxLength: 4096, nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropColumn(
        name: "AnalyzedContent", table: "AiAnalyses");
}
