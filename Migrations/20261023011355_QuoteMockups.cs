using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ShopifyCrm.Migrations
{
    /// <inheritdoc />
    public partial class QuoteMockups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "QuoteMockups",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    QuoteRecordId = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Document = table.Column<string>(type: "jsonb", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuoteMockups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuoteMockups_Quotes_QuoteRecordId",
                        column: x => x.QuoteRecordId,
                        principalTable: "Quotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MockupArtifacts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    QuoteMockupId = table.Column<long>(type: "bigint", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    Png = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MockupArtifacts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MockupArtifacts_QuoteMockups_QuoteMockupId",
                        column: x => x.QuoteMockupId,
                        principalTable: "QuoteMockups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MockupArtifacts_QuoteMockupId_Key",
                table: "MockupArtifacts",
                columns: new[] { "QuoteMockupId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuoteMockups_QuoteRecordId",
                table: "QuoteMockups",
                column: "QuoteRecordId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MockupArtifacts");

            migrationBuilder.DropTable(
                name: "QuoteMockups");
        }
    }
}
