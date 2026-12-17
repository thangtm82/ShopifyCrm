using Microsoft.EntityFrameworkCore.Migrations;


#nullable disable

namespace ShopifyCrm.Migrations
{
    /// <inheritdoc />

    public partial class RepairPendingModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.AddColumn<string>(
                name: "SourceAttachmentHash",
                table: "MockupRevisions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SourceAttachmentId",
                table: "MockupRevisions",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceAttachmentPath",
                table: "MockupRevisions",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.DropColumn(
                name: "SourceAttachmentHash",
                table: "MockupRevisions");

            migrationBuilder.DropColumn(
                name: "SourceAttachmentId",
                table: "MockupRevisions");

            migrationBuilder.DropColumn(
                name: "SourceAttachmentPath",
                table: "MockupRevisions");
        }
    }
}
