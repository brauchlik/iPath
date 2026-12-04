using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class ImageContentHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite cannot add a NOT NULL column without a default. There are no deployed databases yet; a
            // development database with images is recreated (dev.ps1 -Fresh) rather than left with empty hashes.
            migrationBuilder.AddColumn<string>(
                name: "ContentHash",
                table: "CaseImages",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentHash",
                table: "CaseImages");
        }
    }
}
