using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kodex.Migrations
{
    /// <inheritdoc />
    public partial class Marks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "favorites",
                schema: "kodex",
                columns: table => new
                {
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_favorites", x => new { x.person_id, x.document_id });
                    table.ForeignKey(
                        name: "fk_favorites_documents_document_id",
                        column: x => x.document_id,
                        principalSchema: "kodex",
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_favorites_people_person_id",
                        column: x => x.person_id,
                        principalSchema: "kodex",
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "marks",
                schema: "kodex",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page = table.Column<int>(type: "integer", nullable: false),
                    quote = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    note = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visibility = table.Column<string>(type: "text", nullable: false),
                    shared_with = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_marks", x => x.id);
                    table.CheckConstraint("ck_marks_shared_with", "visibility = 'people' or cardinality(shared_with) = 0");
                    table.CheckConstraint("ck_marks_visibility", "visibility in ('private', 'organization', 'people')");
                    table.ForeignKey(
                        name: "fk_marks_documents_document_id",
                        column: x => x.document_id,
                        principalSchema: "kodex",
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_marks_people_owner_id",
                        column: x => x.owner_id,
                        principalSchema: "kodex",
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_favorites_document_id",
                schema: "kodex",
                table: "favorites",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_marks_document_id_page",
                schema: "kodex",
                table: "marks",
                columns: new[] { "document_id", "page" });

            migrationBuilder.CreateIndex(
                name: "ix_marks_owner_id",
                schema: "kodex",
                table: "marks",
                column: "owner_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "favorites",
                schema: "kodex");

            migrationBuilder.DropTable(
                name: "marks",
                schema: "kodex");
        }
    }
}
