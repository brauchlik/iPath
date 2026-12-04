using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class DocumentTree : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "folders_allowed",
                table: "groups",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "imported_on",
                table: "groups",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "folders_allowed",
                table: "communities",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "legacy_id",
                table: "communities",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "imported_on",
                table: "comments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "legacy_id",
                table: "comments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "imported_on",
                table: "cases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "content_hash",
                table: "case_images",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);

            migrationBuilder.CreateTable(
                name: "case_documents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    description = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                    legacy_id = table.Column<int>(type: "integer", nullable: true),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_case_documents", x => x.id);
                    table.ForeignKey(
                        name: "fk_case_documents_case_documents_parent_id",
                        column: x => x.parent_id,
                        principalTable: "case_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_case_documents_cases_case_id",
                        column: x => x.case_id,
                        principalTable: "cases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "group_community_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    community_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_community_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_group_community_links_communities_community_id",
                        column: x => x.community_id,
                        principalTable: "communities",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_group_community_links_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_communities_legacy_id",
                table: "communities",
                column: "legacy_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_comments_legacy_id",
                table: "comments",
                column: "legacy_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_case_images_case_id",
                table: "case_images",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_case_documents_case_id_parent_id_sort_order",
                table: "case_documents",
                columns: new[] { "case_id", "parent_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "ix_case_documents_legacy_id",
                table: "case_documents",
                column: "legacy_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_case_documents_parent_id",
                table: "case_documents",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_group_community_links_community_id",
                table: "group_community_links",
                column: "community_id");

            migrationBuilder.CreateIndex(
                name: "ix_group_community_links_group_id_community_id",
                table: "group_community_links",
                columns: new[] { "group_id", "community_id" },
                unique: true);

            // Every existing image becomes a root-level Image document with its own id and order.
            migrationBuilder.Sql(
                "INSERT INTO case_documents (id, case_id, parent_id, sort_order, kind, created_on, created_by, modified_on, modified_by) SELECT id, case_id, NULL, sort_order, 'Image', created_on, created_by, modified_on, modified_by FROM case_images");

            migrationBuilder.DropIndex(
                name: "ix_case_images_case_id_sort_order",
                table: "case_images");

            migrationBuilder.DropColumn(
                name: "sort_order",
                table: "case_images");

            migrationBuilder.AddForeignKey(
                name: "fk_case_images_case_documents_id",
                table: "case_images",
                column: "id",
                principalTable: "case_documents",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_case_images_case_documents_id",
                table: "case_images");

            migrationBuilder.DropTable(
                name: "case_documents");

            migrationBuilder.DropTable(
                name: "group_community_links");

            migrationBuilder.DropIndex(
                name: "ix_communities_legacy_id",
                table: "communities");

            migrationBuilder.DropIndex(
                name: "ix_comments_legacy_id",
                table: "comments");

            migrationBuilder.DropIndex(
                name: "ix_case_images_case_id",
                table: "case_images");

            migrationBuilder.DropColumn(
                name: "folders_allowed",
                table: "groups");

            migrationBuilder.DropColumn(
                name: "imported_on",
                table: "groups");

            migrationBuilder.DropColumn(
                name: "folders_allowed",
                table: "communities");

            migrationBuilder.DropColumn(
                name: "legacy_id",
                table: "communities");

            migrationBuilder.DropColumn(
                name: "imported_on",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "legacy_id",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "imported_on",
                table: "cases");

            migrationBuilder.AlterColumn<string>(
                name: "content_hash",
                table: "case_images",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AddColumn<int>(
                name: "sort_order",
                table: "case_images",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ix_case_images_case_id_sort_order",
                table: "case_images",
                columns: new[] { "case_id", "sort_order" });
        }
    }
}
