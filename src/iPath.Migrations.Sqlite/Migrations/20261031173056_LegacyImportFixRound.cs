using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class LegacyImportFixRound : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "LegacyImportRuns",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "ImportedOn",
                table: "Communities",
                type: "INTEGER",
                nullable: true);

            // Communities imported before this column existed count as unchanged since their import.
            migrationBuilder.Sql(@"UPDATE ""Communities"" SET ""ImportedOn"" = ""ModifiedOn"" WHERE ""LegacyId"" IS NOT NULL;");

            migrationBuilder.CreateTable(
                name: "LegacyRemovals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    LegacyGroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    LegacyId = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ModifiedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyRemovals", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyRemovals_Kind_LegacyGroupId_LegacyId",
                table: "LegacyRemovals",
                columns: new[] { "Kind", "LegacyGroupId", "LegacyId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LegacyRemovals");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "LegacyImportRuns");

            migrationBuilder.DropColumn(
                name: "ImportedOn",
                table: "Communities");
        }
    }
}
