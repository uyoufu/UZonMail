using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UzonMail.DB.Migrations.SqLite
{
    /// <inheritdoc />
    public partial class SendCoreDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ActualSenderAccountId",
                table: "SendingItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AttachmentUsageIds",
                table: "SendingItems",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AttemptId",
                table: "SendingItems",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FailureCategory",
                table: "SendingItems",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProtocolStatusCode",
                table: "SendingItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RetryAtUtc",
                table: "SendingItems",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAtUtc",
                table: "SendingItems",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AttemptId",
                table: "SendingItemRecipients",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DeliveryStatus",
                table: "SendingItemRecipients",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsHardBounce",
                table: "SendingItemRecipients",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "SendingItemRecipients",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RetryAtUtc",
                table: "SendingItemRecipients",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TriedCount",
                table: "SendingItemRecipients",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "SendingSubmissions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SendingItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    AttemptId = table.Column<Guid>(type: "TEXT", nullable: false),
                    InternetMessageIdKey = table.Column<string>(type: "TEXT", nullable: false),
                    Recipients = table.Column<string>(type: "TEXT", nullable: false),
                    Accepted = table.Column<bool>(type: "INTEGER", nullable: false),
                    Uncertain = table.Column<bool>(type: "INTEGER", nullable: false),
                    _id = table.Column<string>(type: "TEXT", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsHidden = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SendingSubmissions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SendingSubmissions_AttemptId",
                table: "SendingSubmissions",
                column: "AttemptId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SendingSubmissions_InternetMessageIdKey",
                table: "SendingSubmissions",
                column: "InternetMessageIdKey");

            migrationBuilder.CreateIndex(
                name: "IX_SendingSubmissions_SendingItemId",
                table: "SendingSubmissions",
                column: "SendingItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SendingSubmissions");

            migrationBuilder.DropColumn(
                name: "ActualSenderAccountId",
                table: "SendingItems");

            migrationBuilder.DropColumn(
                name: "AttachmentUsageIds",
                table: "SendingItems");

            migrationBuilder.DropColumn(
                name: "AttemptId",
                table: "SendingItems");

            migrationBuilder.DropColumn(
                name: "FailureCategory",
                table: "SendingItems");

            migrationBuilder.DropColumn(
                name: "ProtocolStatusCode",
                table: "SendingItems");

            migrationBuilder.DropColumn(
                name: "RetryAtUtc",
                table: "SendingItems");

            migrationBuilder.DropColumn(
                name: "SubmittedAtUtc",
                table: "SendingItems");

            migrationBuilder.DropColumn(
                name: "AttemptId",
                table: "SendingItemRecipients");

            migrationBuilder.DropColumn(
                name: "DeliveryStatus",
                table: "SendingItemRecipients");

            migrationBuilder.DropColumn(
                name: "IsHardBounce",
                table: "SendingItemRecipients");

            migrationBuilder.DropColumn(
                name: "Reason",
                table: "SendingItemRecipients");

            migrationBuilder.DropColumn(
                name: "RetryAtUtc",
                table: "SendingItemRecipients");

            migrationBuilder.DropColumn(
                name: "TriedCount",
                table: "SendingItemRecipients");
        }
    }
}
