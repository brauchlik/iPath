using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class STORE3CaseJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "case_json_change",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_case_json_change", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "external_case_json",
                columns: table => new
                {
                    profile_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    written_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    sync_attempts = table.Column<int>(type: "integer", nullable: false),
                    sync_failed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sync_error = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_external_case_json", x => new { x.profile_id, x.case_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_case_json_change_case_id",
                table: "case_json_change",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_case_json_change_changed_on",
                table: "case_json_change",
                column: "changed_on");

            migrationBuilder.CreateIndex(
                name: "ix_external_case_json_case_id",
                table: "external_case_json",
                column: "case_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "case_json_change");

            migrationBuilder.DropTable(
                name: "external_case_json");
        }
    }
}
