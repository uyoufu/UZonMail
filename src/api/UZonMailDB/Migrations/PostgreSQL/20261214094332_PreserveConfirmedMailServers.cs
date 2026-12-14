using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UzonMail.DB.Migrations.PostgreSQL
{
    /// <inheritdoc />
    public partial class PreserveConfirmedMailServers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 规范化并合并历史推荐，保留每个域名 ID 最大的记录。
            foreach (var table in new[] { "SmtpInfos", "ImapInfos" })
            {
                migrationBuilder.Sql(
                    $$"""
                    DELETE FROM "{{table}}" WHERE "Id" NOT IN
                        (SELECT MAX("Id") FROM "{{table}}" GROUP BY lower(trim("Domain")));
                    UPDATE "{{table}}" SET "Domain" = lower(trim("Domain"));
                    """
                );
            }
            migrationBuilder.CreateIndex(
                name: "IX_SmtpInfos_Domain",
                table: "SmtpInfos",
                column: "Domain",
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_SmtpInfos_Domain", table: "SmtpInfos");
        }
    }
}
