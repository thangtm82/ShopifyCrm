using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ShopifyCrm.Migrations
{
    /// <inheritdoc />
    public partial class InitialQuotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Quotes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ExternalId = table.Column<int>(type: "integer", nullable: false),
                    Object = table.Column<string>(type: "text", nullable: true),
                    Type = table.Column<string>(type: "text", nullable: true),
                    SubmissionNumber = table.Column<int>(type: "integer", nullable: false),
                    CustomiserId = table.Column<int>(type: "integer", nullable: false),
                    FormId = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Design = table.Column<string>(type: "jsonb", nullable: true),
                    AdClickIds = table.Column<string>(type: "jsonb", nullable: true),
                    UtmParams = table.Column<string>(type: "jsonb", nullable: true),
                    RawPayload = table.Column<string>(type: "jsonb", nullable: false),
                    FirstSyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSyncedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Quotes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QuoteSyncStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Store = table.Column<string>(type: "text", nullable: false),
                    CompletedThrough = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuoteSyncStates", x => x.Id);
                    table.CheckConstraint("CK_Sync_Singleton", "\"Id\" = 1");
                });

            migrationBuilder.CreateTable(
                name: "QuoteFileRecord",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    QuoteRecordId = table.Column<long>(type: "bigint", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    FieldId = table.Column<string>(type: "text", nullable: true),
                    FileIndex = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: true),
                    OriginalFilename = table.Column<string>(type: "text", nullable: true),
                    Url = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuoteFileRecord", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuoteFileRecord_Quotes_QuoteRecordId",
                        column: x => x.QuoteRecordId,
                        principalTable: "Quotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuoteResponseRecord",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    QuoteRecordId = table.Column<long>(type: "bigint", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    FieldId = table.Column<string>(type: "text", nullable: true),
                    Label = table.Column<string>(type: "text", nullable: true),
                    InputType = table.Column<string>(type: "text", nullable: true),
                    Value = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuoteResponseRecord", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuoteResponseRecord_Quotes_QuoteRecordId",
                        column: x => x.QuoteRecordId,
                        principalTable: "Quotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "QuoteStatusChange",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    QuoteRecordId = table.Column<long>(type: "bigint", nullable: false),
                    ChangedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    OldStatus = table.Column<string>(type: "text", nullable: false),
                    NewStatus = table.Column<string>(type: "text", nullable: false),
                    Actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuoteStatusChange", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuoteStatusChange_Quotes_QuoteRecordId",
                        column: x => x.QuoteRecordId,
                        principalTable: "Quotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuoteFileRecord_QuoteRecordId_Position",
                table: "QuoteFileRecord",
                columns: new[] { "QuoteRecordId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuoteResponseRecord_QuoteRecordId_Position",
                table: "QuoteResponseRecord",
                columns: new[] { "QuoteRecordId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Quotes_CreatedAt_Id",
                table: "Quotes",
                columns: new[] { "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Quotes_ExternalId",
                table: "Quotes",
                column: "ExternalId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuoteStatusChange_QuoteRecordId",
                table: "QuoteStatusChange",
                column: "QuoteRecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QuoteFileRecord");

            migrationBuilder.DropTable(
                name: "QuoteResponseRecord");

            migrationBuilder.DropTable(
                name: "QuoteStatusChange");

            migrationBuilder.DropTable(
                name: "QuoteSyncStates");

            migrationBuilder.DropTable(
                name: "Quotes");
        }
    }
}
