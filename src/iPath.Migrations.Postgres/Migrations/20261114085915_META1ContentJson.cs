using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class META1ContentJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The content columns are dropped without moving data; a database that holds any would lose it silently.
            // DO with a string literal, not dollar quoting: the dollar form fails in Npgsql's migration command here.
            migrationBuilder.Sql(
                """
                DO 'BEGIN
                    IF EXISTS (SELECT 1 FROM cases)
                        OR EXISTS (SELECT 1 FROM case_documents)
                        OR EXISTS (SELECT 1 FROM communities WHERE accepts_registrations OR folders_allowed OR description IS NOT NULL OR portal_text IS NOT NULL) THEN
                        RAISE EXCEPTION ''This database predates META1 (content columns moved into JSON): recreate it, see docs/first-real-import.md'';
                    END IF;
                END';
                """);

            migrationBuilder.DropColumn(
                name: "accepts_registrations",
                table: "communities");

            migrationBuilder.DropColumn(
                name: "description",
                table: "communities");

            migrationBuilder.DropColumn(
                name: "folders_allowed",
                table: "communities");

            migrationBuilder.DropColumn(
                name: "portal_text",
                table: "communities");

            migrationBuilder.DropColumn(
                name: "accession_no",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "body_site_code",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "case_type",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "description",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "description_format",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "legacy_description_html",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "legacy_type",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "description",
                table: "case_documents");

            migrationBuilder.DropColumn(
                name: "host",
                table: "case_documents");

            migrationBuilder.DropColumn(
                name: "stain",
                table: "case_documents");

            migrationBuilder.DropColumn(
                name: "title",
                table: "case_documents");

            migrationBuilder.DropColumn(
                name: "url",
                table: "case_documents");

            migrationBuilder.AddColumn<string>(
                name: "content",
                table: "cases",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "metadata",
                table: "case_documents",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "content",
                table: "cases");

            migrationBuilder.DropColumn(
                name: "metadata",
                table: "case_documents");

            migrationBuilder.AddColumn<bool>(
                name: "accepts_registrations",
                table: "communities",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "communities",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "folders_allowed",
                table: "communities",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "portal_text",
                table: "communities",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "accession_no",
                table: "cases",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "body_site_code",
                table: "cases",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "case_type",
                table: "cases",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "cases",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "description_format",
                table: "cases",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "legacy_description_html",
                table: "cases",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "legacy_type",
                table: "cases",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "case_documents",
                type: "character varying(10000)",
                maxLength: 10000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "host",
                table: "case_documents",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stain",
                table: "case_documents",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "title",
                table: "case_documents",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "url",
                table: "case_documents",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);
        }
    }
}
