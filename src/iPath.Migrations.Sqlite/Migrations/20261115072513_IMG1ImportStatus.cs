using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class IMG1ImportStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImportStatus",
                table: "CaseImages",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseImages_ImportStatus",
                table: "CaseImages",
                column: "ImportStatus");

            // Every image row without an original is a placeholder the import made (nothing else creates one): it waits for the check pass.
            migrationBuilder.Sql("UPDATE CaseImages SET ImportStatus = 'NotChecked' WHERE ContentHash IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CaseImages_ImportStatus",
                table: "CaseImages");

            migrationBuilder.DropColumn(
                name: "ImportStatus",
                table: "CaseImages");
        }
    }
}
