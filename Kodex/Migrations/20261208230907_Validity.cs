using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kodex.Migrations
{
    /// <inheritdoc />
    public partial class Validity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "replaced_by",
                schema: "kodex",
                table: "documents",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "validity",
                schema: "kodex",
                table: "documents",
                type: "text",
                nullable: false,
                defaultValue: "in-force");

            migrationBuilder.AddColumn<string>(
                name: "validity_note",
                schema: "kodex",
                table: "documents",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "validity_set_at",
                schema: "kodex",
                table: "documents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "validity_set_by",
                schema: "kodex",
                table: "documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_documents_validity_set_by",
                schema: "kodex",
                table: "documents",
                column: "validity_set_by");

            migrationBuilder.AddCheckConstraint(
                name: "ck_documents_replaced_by",
                schema: "kodex",
                table: "documents",
                sql: "(validity = 'replaced') = (replaced_by is not null)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_documents_validity",
                schema: "kodex",
                table: "documents",
                sql: "validity in ('in-force', 'replaced', 'withdrawn')");

            migrationBuilder.AddForeignKey(
                name: "fk_documents_person_validity_set_by",
                schema: "kodex",
                table: "documents",
                column: "validity_set_by",
                principalSchema: "kodex",
                principalTable: "people",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_documents_person_validity_set_by",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropIndex(
                name: "ix_documents_validity_set_by",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropCheckConstraint(
                name: "ck_documents_replaced_by",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropCheckConstraint(
                name: "ck_documents_validity",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "replaced_by",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "validity",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "validity_note",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "validity_set_at",
                schema: "kodex",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "validity_set_by",
                schema: "kodex",
                table: "documents");
        }
    }
}
