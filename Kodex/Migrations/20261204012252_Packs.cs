using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kodex.Migrations
{
    /// <inheritdoc />
    public partial class Packs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "packs",
                schema: "kodex",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    visibility = table.Column<string>(type: "text", nullable: false),
                    shared_with = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_packs", x => x.id);
                    table.CheckConstraint("ck_packs_owner", "(owner_id is null) = (visibility = 'everyone')");
                    table.CheckConstraint("ck_packs_shared_with", "visibility = 'people' or cardinality(shared_with) = 0");
                    table.CheckConstraint("ck_packs_visibility", "visibility in ('private', 'organization', 'people', 'everyone')");
                    table.ForeignKey(
                        name: "fk_packs_people_owner_id",
                        column: x => x.owner_id,
                        principalSchema: "kodex",
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "pack_documents",
                schema: "kodex",
                columns: table => new
                {
                    pack_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    added_by = table.Column<Guid>(type: "uuid", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pack_documents", x => new { x.pack_id, x.document_id });
                    table.ForeignKey(
                        name: "fk_pack_documents_documents_document_id",
                        column: x => x.document_id,
                        principalSchema: "kodex",
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_pack_documents_packs_pack_id",
                        column: x => x.pack_id,
                        principalSchema: "kodex",
                        principalTable: "packs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pack_documents_people_added_by",
                        column: x => x.added_by,
                        principalSchema: "kodex",
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pack_documents_added_by",
                schema: "kodex",
                table: "pack_documents",
                column: "added_by");

            migrationBuilder.CreateIndex(
                name: "ix_pack_documents_document_id",
                schema: "kodex",
                table: "pack_documents",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_packs_owner_id",
                schema: "kodex",
                table: "packs",
                column: "owner_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pack_documents",
                schema: "kodex");

            migrationBuilder.DropTable(
                name: "packs",
                schema: "kodex");
        }
    }
}
