using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class LegacyImportFixRound : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "legacy_import_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "imported_on",
                table: "communities",
                type: "timestamp with time zone",
                nullable: true);

            // Communities imported before this column existed count as unchanged since their import.
            migrationBuilder.Sql(@"UPDATE communities SET imported_on = modified_on WHERE legacy_id IS NOT NULL;");

            migrationBuilder.CreateTable(
                name: "legacy_removals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    legacy_group_id = table.Column<int>(type: "integer", nullable: false),
                    legacy_id = table.Column<int>(type: "integer", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legacy_removals", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_legacy_removals_kind_legacy_group_id_legacy_id",
                table: "legacy_removals",
                columns: new[] { "kind", "legacy_group_id", "legacy_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "legacy_removals");

            migrationBuilder.DropColumn(
                name: "version",
                table: "legacy_import_runs");

            migrationBuilder.DropColumn(
                name: "imported_on",
                table: "communities");
        }
    }
}
