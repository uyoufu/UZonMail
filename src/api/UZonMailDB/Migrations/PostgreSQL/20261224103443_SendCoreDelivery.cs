using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace UzonMail.DB.Migrations.PostgreSQL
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
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AttachmentUsageIds",
                table: "SendingItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AttemptId",
                table: "SendingItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FailureCategory",
                table: "SendingItems",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProtocolStatusCode",
                table: "SendingItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RetryAtUtc",
                table: "SendingItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SubmittedAtUtc",
                table: "SendingItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AttemptId",
                table: "SendingItemRecipients",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DeliveryStatus",
                table: "SendingItemRecipients",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsHardBounce",
                table: "SendingItemRecipients",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "SendingItemRecipients",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RetryAtUtc",
                table: "SendingItemRecipients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TriedCount",
                table: "SendingItemRecipients",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "SendingSubmissions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SendingItemId = table.Column<long>(type: "bigint", nullable: false),
                    AttemptId = table.Column<Guid>(type: "uuid", nullable: false),
                    InternetMessageIdKey = table.Column<string>(type: "text", nullable: false),
                    Recipients = table.Column<string>(type: "text", nullable: false),
                    Accepted = table.Column<bool>(type: "boolean", nullable: false),
                    Uncertain = table.Column<bool>(type: "boolean", nullable: false),
                    _id = table.Column<string>(type: "text", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsHidden = table.Column<bool>(type: "boolean", nullable: false)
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
