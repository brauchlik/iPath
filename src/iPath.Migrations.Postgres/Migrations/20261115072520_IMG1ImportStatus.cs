using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class IMG1ImportStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "import_status",
                table: "case_images",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_case_images_import_status",
                table: "case_images",
                column: "import_status");

            // Every image row without an original is a placeholder the import made (nothing else creates one): it waits for the check pass.
            migrationBuilder.Sql("UPDATE case_images SET import_status = 'NotChecked' WHERE content_hash IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_case_images_import_status",
                table: "case_images");

            migrationBuilder.DropColumn(
                name: "import_status",
                table: "case_images");
        }
    }
}
