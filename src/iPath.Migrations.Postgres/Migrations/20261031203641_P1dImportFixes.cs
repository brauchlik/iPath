using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class P1dImportFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "document_id",
                table: "comments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "comments_hidden_until_own_comment",
                table: "cases",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "legacy_allow_add",
                table: "cases",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "legacy_type",
                table: "cases",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "host",
                table: "case_documents",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "url",
                table: "case_documents",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "case_visits",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_visited_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_case_visits", x => x.id);
                    table.ForeignKey(
                        name: "fk_case_visits_cases_case_id",
                        column: x => x.case_id,
                        principalTable: "cases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_case_visits_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_comments_document_id",
                table: "comments",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_case_visits_case_id",
                table: "case_visits",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_case_visits_user_id_case_id",
                table: "case_visits",
                columns: new[] { "user_id", "case_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_comments_case_documents_document_id",
                table: "comments",
                column: "document_id",
                principalTable: "case_documents",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_comments_case_documents_document_id",
                table: "comments");

            migrationBuilder.DropTable(
                name: "case_visits");

            migrationBuilder.DropIndex(
                name: "ix_comments_document_id",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "document_id",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "comments_hidden_until_own_comment",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "legacy_allow_add",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "legacy_type",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "host",
                table: "case_documents");

            migrationBuilder.DropColumn(
                name: "url",
                table: "case_documents");
        }
    }
}
