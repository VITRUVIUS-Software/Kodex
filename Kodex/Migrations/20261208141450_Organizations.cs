using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kodex.Migrations
{
    /// <inheritdoc />
    public partial class Organizations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "organization_id",
                schema: "kodex",
                table: "packs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "organization_id",
                schema: "kodex",
                table: "marks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_packs_organization",
                schema: "kodex",
                table: "packs",
                sql: "visibility = 'organization' or organization_id is null");

            migrationBuilder.AddCheckConstraint(
                name: "ck_marks_organization",
                schema: "kodex",
                table: "marks",
                sql: "visibility = 'organization' or organization_id is null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_packs_organization",
                schema: "kodex",
                table: "packs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_marks_organization",
                schema: "kodex",
                table: "marks");

            migrationBuilder.DropColumn(
                name: "organization_id",
                schema: "kodex",
                table: "packs");

            migrationBuilder.DropColumn(
                name: "organization_id",
                schema: "kodex",
                table: "marks");
        }
    }
}
