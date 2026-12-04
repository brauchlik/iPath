using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class META1ContentJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The content columns are dropped without moving data; a database that holds any would lose it silently.
            // Sqlite has no RAISE outside a trigger: inserting into a guarded temporary table aborts the migration only when rows exist.
            migrationBuilder.Sql("DROP TABLE IF EXISTS temp.\"META1Guard\";");
            migrationBuilder.Sql("CREATE TEMP TABLE \"META1Guard\" (\"Id\" INTEGER);");
            migrationBuilder.Sql(
                """
                CREATE TEMP TRIGGER "META1GuardTrigger" BEFORE INSERT ON "META1Guard"
                BEGIN
                    SELECT RAISE(ABORT, 'This database predates META1 (content columns moved into JSON): recreate it, see docs/first-real-import.md');
                END;
                """);
            migrationBuilder.Sql(
                """
                INSERT INTO "META1Guard" ("Id")
                SELECT 1 WHERE EXISTS (SELECT 1 FROM "Cases")
                    OR EXISTS (SELECT 1 FROM "CaseDocuments")
                    OR EXISTS (SELECT 1 FROM "Communities" WHERE "AcceptsRegistrations" OR "FoldersAllowed" OR "Description" IS NOT NULL OR "PortalText" IS NOT NULL);
                """);
            migrationBuilder.Sql("DROP TABLE \"META1Guard\";");

            migrationBuilder.DropColumn(
                name: "AcceptsRegistrations",
                table: "Communities");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "Communities");

            migrationBuilder.DropColumn(
                name: "FoldersAllowed",
                table: "Communities");

            migrationBuilder.DropColumn(
                name: "PortalText",
                table: "Communities");

            migrationBuilder.DropColumn(
                name: "AccessionNo",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "BodySiteCode",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "CaseType",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "DescriptionFormat",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "LegacyDescriptionHtml",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "LegacyType",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "CaseDocuments");

            migrationBuilder.DropColumn(
                name: "Host",
                table: "CaseDocuments");

            migrationBuilder.DropColumn(
                name: "Stain",
                table: "CaseDocuments");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "CaseDocuments");

            migrationBuilder.DropColumn(
                name: "Url",
                table: "CaseDocuments");

            migrationBuilder.AddColumn<string>(
                name: "Content",
                table: "Cases",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "Metadata",
                table: "CaseDocuments",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Content",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "Metadata",
                table: "CaseDocuments");

            migrationBuilder.AddColumn<bool>(
                name: "AcceptsRegistrations",
                table: "Communities",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Communities",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FoldersAllowed",
                table: "Communities",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "PortalText",
                table: "Communities",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AccessionNo",
                table: "Cases",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BodySiteCode",
                table: "Cases",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CaseType",
                table: "Cases",
                type: "TEXT",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Cases",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DescriptionFormat",
                table: "Cases",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LegacyDescriptionHtml",
                table: "Cases",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegacyType",
                table: "Cases",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "CaseDocuments",
                type: "TEXT",
                maxLength: 10000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Host",
                table: "CaseDocuments",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Stain",
                table: "CaseDocuments",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "CaseDocuments",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Url",
                table: "CaseDocuments",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);
        }
    }
}
