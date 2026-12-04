using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class LegacyGroupImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "legacy_import_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    legacy_group_id = table.Column<int>(type: "integer", nullable: false),
                    started_by = table.Column<Guid>(type: "uuid", nullable: false),
                    started_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    phase = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    cursor = table.Column<int>(type: "integer", nullable: false),
                    planned = table.Column<bool>(type: "boolean", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: true),
                    counts_json = table.Column<string>(type: "text", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legacy_import_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "legacy_group_import_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    finished_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legacy_group_import_jobs", x => x.id);
                    table.ForeignKey(
                        name: "fk_legacy_group_import_jobs_legacy_import_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "legacy_import_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "legacy_import_log_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legacy_import_log_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_legacy_import_log_lines_legacy_import_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "legacy_import_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "legacy_import_review_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    legacy_id = table.Column<int>(type: "integer", nullable: false),
                    parent_legacy_id = table.Column<int>(type: "integer", nullable: true),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    case_count = table.Column<int>(type: "integer", nullable: false),
                    image_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legacy_import_review_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_legacy_import_review_items_legacy_import_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "legacy_import_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_legacy_group_import_jobs_run_id",
                table: "legacy_group_import_jobs",
                column: "run_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_legacy_group_import_jobs_status_finished_on",
                table: "legacy_group_import_jobs",
                columns: new[] { "status", "finished_on" });

            migrationBuilder.CreateIndex(
                name: "ix_legacy_group_import_jobs_status_next_attempt_on",
                table: "legacy_group_import_jobs",
                columns: new[] { "status", "next_attempt_on" });

            migrationBuilder.CreateIndex(
                name: "ix_legacy_import_log_lines_run_id_at",
                table: "legacy_import_log_lines",
                columns: new[] { "run_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_legacy_import_review_items_run_id_kind_legacy_id",
                table: "legacy_import_review_items",
                columns: new[] { "run_id", "kind", "legacy_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_legacy_import_runs_legacy_group_id",
                table: "legacy_import_runs",
                column: "legacy_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_legacy_import_runs_started_on",
                table: "legacy_import_runs",
                column: "started_on");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "legacy_group_import_jobs");

            migrationBuilder.DropTable(
                name: "legacy_import_log_lines");

            migrationBuilder.DropTable(
                name: "legacy_import_review_items");

            migrationBuilder.DropTable(
                name: "legacy_import_runs");
        }
    }
}
