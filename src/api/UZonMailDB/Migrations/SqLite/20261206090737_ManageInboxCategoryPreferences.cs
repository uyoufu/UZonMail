using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UzonMail.DB.Migrations.SqLite
{
    /// <inheritdoc />
    public partial class ManageInboxCategoryPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsManuallyUnread",
                table: "MailConversationCategories",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsMuted",
                table: "MailConversationCategories",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPinned",
                table: "MailConversationCategories",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Priority",
                table: "MailConversationCategories",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "Remark",
                table: "MailConversationCategories",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MailConversationCategoryTags",
                columns: table => new
                {
                    CategoryId = table.Column<long>(type: "INTEGER", nullable: false),
                    MailTagId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MailConversationCategoryTags", x => new { x.CategoryId, x.MailTagId });
                    table.ForeignKey(
                        name: "FK_MailConversationCategoryTags_MailConversationCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "MailConversationCategories",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MailConversationCategoryTags_MailTags_MailTagId",
                        column: x => x.MailTagId,
                        principalTable: "MailTags",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_MailConversationCategoryTags_MailTagId",
                table: "MailConversationCategoryTags",
                column: "MailTagId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MailConversationCategoryTags");

            migrationBuilder.DropColumn(
                name: "IsManuallyUnread",
                table: "MailConversationCategories");

            migrationBuilder.DropColumn(
                name: "IsMuted",
                table: "MailConversationCategories");

            migrationBuilder.DropColumn(
                name: "IsPinned",
                table: "MailConversationCategories");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "MailConversationCategories");

            migrationBuilder.DropColumn(
                name: "Remark",
                table: "MailConversationCategories");
        }
    }
}
