using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kodex.Migrations
{
    /// <inheritdoc />
    public partial class Settings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "settings",
                schema: "kodex",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    anonymous_read = table.Column<bool>(type: "boolean", nullable: false),
                    sso_access = table.Column<string>(type: "text", nullable: false),
                    scan_minutes = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settings", x => x.id);
                    table.CheckConstraint("ck_settings_single", "id = 1");
                    table.CheckConstraint("ck_settings_sso_access", "sso_access in ('all', 'list')");
                });

            migrationBuilder.InsertData(
                schema: "kodex",
                table: "settings",
                columns: new[] { "id", "anonymous_read", "name", "scan_minutes", "sso_access" },
                values: new object[] { 1, false, "Kodex", 10, "list" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "settings",
                schema: "kodex");
        }
    }
}
