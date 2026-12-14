using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kodex.Migrations
{
    /// <inheritdoc />
    public partial class Ocr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ocr",
                schema: "kodex",
                table: "documents",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_documents_ocr",
                schema: "kodex",
                table: "documents",
                sql: "ocr in ('done', 'failed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_documents_ocr",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "ocr",
                schema: "kodex",
                table: "documents");
        }
    }
}
