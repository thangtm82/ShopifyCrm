using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShopifyCrm.Models;
#nullable disable
namespace ShopifyCrm.Migrations;
[DbContext(typeof(CrmDbContext))]
[Migration("20261215000000_AddZohoReplyMetadata")]
public partial class AddZohoReplyMetadata : Migration
{
    protected override void Up(MigrationBuilder m) { m.AddColumn<string>("Subject", "ZohoConversationMessages", maxLength: 512, nullable: true); m.AddColumn<string>("Sender", "ZohoConversationMessages", maxLength: 320, nullable: true); m.AddColumn<string>("ProviderStatus2", "ZohoConversationMessages", maxLength: 40, nullable: true); m.AddColumn<bool>("IsProviderReply", "ZohoConversationMessages", nullable: false, defaultValue: false); }
    protected override void Down(MigrationBuilder m) { m.DropColumn("Subject", "ZohoConversationMessages"); m.DropColumn("Sender", "ZohoConversationMessages"); m.DropColumn("ProviderStatus2", "ZohoConversationMessages"); m.DropColumn("IsProviderReply", "ZohoConversationMessages"); }
}