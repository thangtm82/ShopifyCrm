using Microsoft.EntityFrameworkCore.Infrastructure;
using ShopifyCrm.Models;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace ShopifyCrm.Migrations;
[DbContext(typeof(CrmDbContext))]
[Migration("20261215010000_AddZohoReplyImages")]
public partial class AddZohoReplyImages : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.CreateTable("ZohoReplyImages", t => new { Id = t.Column<long>(type: "bigint", nullable: false).Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn), MessageId = t.Column<long>(type: "bigint", nullable: false), ZohoMessageId = t.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false), FolderId = t.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false), Kind = t.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false), AttachmentId = t.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true), ContentId = t.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true), FileName = t.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false), ContentType = t.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false), Content = t.Column<byte[]>(nullable: false), Size = t.Column<long>(type: "bigint", nullable: false), Sha256 = t.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false) }, constraints: t => { t.PrimaryKey("PK_ZohoReplyImages", x => x.Id); t.ForeignKey(name: "FK_ZohoReplyImages_ZohoConversationMessages_MessageId", column: x => x.MessageId, principalTable: "ZohoConversationMessages", principalColumn: "Id", onDelete: ReferentialAction.Cascade); });
        m.CreateIndex(name: "IX_ZohoReplyImages_ZohoMessageId_Kind_AttachmentId_ContentId", table: "ZohoReplyImages", columns: new[] { "ZohoMessageId", "Kind", "AttachmentId", "ContentId" }, unique: true);
        m.CreateIndex(name: "IX_ZohoReplyImages_MessageId", table: "ZohoReplyImages", column: "MessageId");
    }
    protected override void Down(MigrationBuilder m) => m.DropTable("ZohoReplyImages");
}
