using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShopifyCrm.Migrations
{
    /// <inheritdoc />

    public partial class AddReplyDeliveryRecipientEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RecipientEmail",
                table: "ReplyDeliveries",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecipientEmail",
                table: "ReplyDeliveries");
        }
    }
}
