using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UzonMail.DB.Migrations.SqLite
{
    /// <inheritdoc />
    public partial class EnhanceReceivingInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "InboxRequestId",
                table: "SendingGroups",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DisplayMode",
                table: "MailTags",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Icon",
                table: "MailTags",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "OpenedAtUtc",
                table: "MailConversationMessages",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Variables",
                table: "EmailTemplates",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SendingGroups_UserId_InboxRequestId",
                table: "SendingGroups",
                columns: new[] { "UserId", "InboxRequestId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SendingGroups_UserId_InboxRequestId",
                table: "SendingGroups");

            migrationBuilder.DropColumn(
                name: "InboxRequestId",
                table: "SendingGroups");

            migrationBuilder.DropColumn(
                name: "DisplayMode",
                table: "MailTags");

            migrationBuilder.DropColumn(
                name: "Icon",
                table: "MailTags");

            migrationBuilder.DropColumn(
                name: "OpenedAtUtc",
                table: "MailConversationMessages");

            migrationBuilder.DropColumn(
                name: "Variables",
                table: "EmailTemplates");
        }
    }
}
