using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ShopifyCrm.Migrations
{
    /// <inheritdoc />

    public partial class ResolvePendingModelChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.CreateTable(
                name: "ReplyDeliveries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ConversationId = table.Column<long>(type: "bigint", nullable: false),
                    SourceMessageId = table.Column<long>(type: "bigint", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    ZohoMessageId = table.Column<string>(type: "text", nullable: true),
                    ParentZohoMessageId = table.Column<string>(type: "character varying(262144)", maxLength: 262144, nullable: false),
                    Subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplyDeliveries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ZohoConversations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ThreadId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    QuoteRecordId = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReminderOptOut = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZohoConversations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZohoConversations_Quotes_QuoteRecordId",
                        column: x => x.QuoteRecordId,
                        principalTable: "Quotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ZohoConversationMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ConversationId = table.Column<long>(type: "bigint", nullable: false),
                    ZohoMessageId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    InReplyTo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    References = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ConversationToken = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    IsInbound = table.Column<bool>(type: "boolean", nullable: false),
                    Body = table.Column<string>(type: "character varying(262144)", maxLength: 262144, nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZohoConversationMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZohoConversationMessages_ZohoConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "ZohoConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AiAnalyses",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MessageId = table.Column<long>(type: "bigint", nullable: false),
                    Intent = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Confidence = table.Column<decimal>(type: "numeric", nullable: false),
                    CustomerRequest = table.Column<string>(type: "text", nullable: false),
                    RequestedChanges = table.Column<string>(type: "text", nullable: false),
                    ImageReferences = table.Column<string>(type: "text", nullable: false),
                    NeedsHumanReview = table.Column<bool>(type: "boolean", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiAnalyses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiAnalyses_ZohoConversationMessages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "ZohoConversationMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MockupRevisions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ConversationId = table.Column<long>(type: "bigint", nullable: false),
                    SourceMessageId = table.Column<long>(type: "bigint", nullable: false),
                    QuoteRecordId = table.Column<long>(type: "bigint", nullable: false),
                    RequestedChanges = table.Column<string>(type: "text", nullable: false),
                    PromptHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ZohoConversationId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MockupRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MockupRevisions_Quotes_QuoteRecordId",
                        column: x => x.QuoteRecordId,
                        principalTable: "Quotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MockupRevisions_ZohoConversationMessages_SourceMessageId",
                        column: x => x.SourceMessageId,
                        principalTable: "ZohoConversationMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MockupRevisions_ZohoConversations_ZohoConversationId",
                        column: x => x.ZohoConversationId,
                        principalTable: "ZohoConversations",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ZohoAttachments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MessageId = table.Column<long>(type: "bigint", nullable: false),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    StoredPath = table.Column<string>(type: "text", nullable: false),
                    Rejected = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZohoAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ZohoAttachments_ZohoConversationMessages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "ZohoConversationMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiAnalyses_MessageId",
                table: "AiAnalyses",
                column: "MessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MockupRevisions_ConversationId_SourceMessageId",
                table: "MockupRevisions",
                columns: new[] { "ConversationId", "SourceMessageId" });

            migrationBuilder.CreateIndex(
                name: "IX_MockupRevisions_QuoteRecordId",
                table: "MockupRevisions",
                column: "QuoteRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_MockupRevisions_SourceMessageId",
                table: "MockupRevisions",
                column: "SourceMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_MockupRevisions_ZohoConversationId",
                table: "MockupRevisions",
                column: "ZohoConversationId");


            migrationBuilder.CreateIndex(
                name: "IX_ReplyDeliveries_IdempotencyKey",
                table: "ReplyDeliveries",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZohoAttachments_MessageId_FileName",
                table: "ZohoAttachments",
                columns: new[] { "MessageId", "FileName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZohoConversationMessages_ConversationId",
                table: "ZohoConversationMessages",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_ZohoConversationMessages_ZohoMessageId",
                table: "ZohoConversationMessages",
                column: "ZohoMessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ZohoConversations_QuoteRecordId",
                table: "ZohoConversations",
                column: "QuoteRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_ZohoConversations_ThreadId",
                table: "ZohoConversations",
                column: "ThreadId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiAnalyses");

            migrationBuilder.DropTable(
                name: "MockupRevisions");


            migrationBuilder.DropTable(
                name: "ReplyDeliveries");

            migrationBuilder.DropTable(
                name: "ZohoAttachments");

            migrationBuilder.DropTable(
                name: "ZohoConversationMessages");

            migrationBuilder.DropTable(
                name: "ZohoConversations");
        }
    }
}
