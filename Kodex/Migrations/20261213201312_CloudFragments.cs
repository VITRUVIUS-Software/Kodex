using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kodex.Migrations
{
    /// <inheritdoc />
    public partial class CloudFragments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "cloud_fragments",
                schema: "kodex",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.UpdateData(
                schema: "kodex",
                table: "settings",
                keyColumn: "id",
                keyValue: 1,
                column: "cloud_fragments",
                value: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "cloud_fragments",
                schema: "kodex",
                table: "settings");
        }
    }
}
