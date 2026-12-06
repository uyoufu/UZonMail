using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace UzonMail.DB.Migrations.PostgreSQL
{
    /// <inheritdoc />
    public partial class ManageInboxConversations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TodoMailBranchMessages");

            migrationBuilder.DropTable(
                name: "TodoMailBranchSourceMessages");

            migrationBuilder.DropTable(
                name: "TodoMailBranches");

            migrationBuilder.DropTable(
                name: "TodoTasks");

            migrationBuilder.DropIndex(
                name: "IX_MailConversations_UserId_LastMessageAtUtc_Id",
                table: "MailConversations");

            migrationBuilder.AddColumn<long>(
                name: "CategoryId",
                table: "MailConversations",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomTitle",
                table: "MailConversations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsManuallyUnread",
                table: "MailConversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsMuted",
                table: "MailConversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPinned",
                table: "MailConversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Priority",
                table: "MailConversations",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "Remark",
                table: "MailConversations",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MailConversationCategories",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    _id = table.Column<string>(type: "text", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsHidden = table.Column<bool>(type: "boolean", nullable: false),
                    OrganizationId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MailConversationCategories", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MailConversations_CategoryId",
                table: "MailConversations",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_MailConversations_UserId_CategoryId_IsPinned_Priority_LastM~",
                table: "MailConversations",
                columns: new[] { "UserId", "CategoryId", "IsPinned", "Priority", "LastMessageAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MailConversationCategories_UserId_NormalizedName",
                table: "MailConversationCategories",
                columns: new[] { "UserId", "NormalizedName" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_MailConversations_MailConversationCategories_CategoryId",
                table: "MailConversations",
                column: "CategoryId",
                principalTable: "MailConversationCategories",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MailConversations_MailConversationCategories_CategoryId",
                table: "MailConversations");

            migrationBuilder.DropTable(
                name: "MailConversationCategories");

            migrationBuilder.DropIndex(
                name: "IX_MailConversations_CategoryId",
                table: "MailConversations");

            migrationBuilder.DropIndex(
                name: "IX_MailConversations_UserId_CategoryId_IsPinned_Priority_LastM~",
                table: "MailConversations");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                table: "MailConversations");

            migrationBuilder.DropColumn(
                name: "CustomTitle",
                table: "MailConversations");

            migrationBuilder.DropColumn(
                name: "IsManuallyUnread",
                table: "MailConversations");

            migrationBuilder.DropColumn(
                name: "IsMuted",
                table: "MailConversations");

            migrationBuilder.DropColumn(
                name: "IsPinned",
                table: "MailConversations");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "MailConversations");

            migrationBuilder.DropColumn(
                name: "Remark",
                table: "MailConversations");

            migrationBuilder.CreateTable(
                name: "TodoTasks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Description = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                    DueAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsHidden = table.Column<bool>(type: "boolean", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    _id = table.Column<string>(type: "text", nullable: false),
                    OrganizationId = table.Column<long>(type: "bigint", nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TodoTasks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TodoMailBranches",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SourceConversationId = table.Column<long>(type: "bigint", nullable: false),
                    TodoTaskId = table.Column<long>(type: "bigint", nullable: false),
                    BranchSubject = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsHidden = table.Column<bool>(type: "boolean", nullable: false),
                    _id = table.Column<string>(type: "text", nullable: false),
                    RootSendingItemId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TodoMailBranches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TodoMailBranches_MailConversations_SourceConversationId",
                        column: x => x.SourceConversationId,
                        principalTable: "MailConversations",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_TodoMailBranches_TodoTasks_TodoTaskId",
                        column: x => x.TodoTaskId,
                        principalTable: "TodoTasks",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "TodoMailBranchMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MailConversationMessageId = table.Column<long>(type: "bigint", nullable: false),
                    TodoMailBranchId = table.Column<long>(type: "bigint", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsHidden = table.Column<bool>(type: "boolean", nullable: false),
                    _id = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TodoMailBranchMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TodoMailBranchMessages_MailConversationMessages_MailConvers~",
                        column: x => x.MailConversationMessageId,
                        principalTable: "MailConversationMessages",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_TodoMailBranchMessages_TodoMailBranches_TodoMailBranchId",
                        column: x => x.TodoMailBranchId,
                        principalTable: "TodoMailBranches",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "TodoMailBranchSourceMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MailConversationMessageId = table.Column<long>(type: "bigint", nullable: false),
                    TodoMailBranchId = table.Column<long>(type: "bigint", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsHidden = table.Column<bool>(type: "boolean", nullable: false),
                    _id = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TodoMailBranchSourceMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TodoMailBranchSourceMessages_MailConversationMessages_MailC~",
                        column: x => x.MailConversationMessageId,
                        principalTable: "MailConversationMessages",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_TodoMailBranchSourceMessages_TodoMailBranches_TodoMailBranc~",
                        column: x => x.TodoMailBranchId,
                        principalTable: "TodoMailBranches",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_MailConversations_UserId_LastMessageAtUtc_Id",
                table: "MailConversations",
                columns: new[] { "UserId", "LastMessageAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TodoMailBranches_SourceConversationId_Id",
                table: "TodoMailBranches",
                columns: new[] { "SourceConversationId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TodoMailBranches_TodoTaskId",
                table: "TodoMailBranches",
                column: "TodoTaskId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TodoMailBranchMessages_MailConversationMessageId",
                table: "TodoMailBranchMessages",
                column: "MailConversationMessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TodoMailBranchMessages_TodoMailBranchId_MailConversationMes~",
                table: "TodoMailBranchMessages",
                columns: new[] { "TodoMailBranchId", "MailConversationMessageId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TodoMailBranchSourceMessages_MailConversationMessageId",
                table: "TodoMailBranchSourceMessages",
                column: "MailConversationMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_TodoMailBranchSourceMessages_TodoMailBranchId_MailConversat~",
                table: "TodoMailBranchSourceMessages",
                columns: new[] { "TodoMailBranchId", "MailConversationMessageId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TodoTasks_UserId_Status_DueAtUtc_Id",
                table: "TodoTasks",
                columns: new[] { "UserId", "Status", "DueAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TodoTasks_UserId_UpdatedAtUtc_Id",
                table: "TodoTasks",
                columns: new[] { "UserId", "UpdatedAtUtc", "Id" });
        }
    }
}
