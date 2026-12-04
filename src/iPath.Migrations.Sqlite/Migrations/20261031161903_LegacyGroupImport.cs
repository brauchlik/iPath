using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class LegacyGroupImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LegacyImportRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    LegacyGroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedBy = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    FinishedOn = table.Column<long>(type: "INTEGER", nullable: true),
                    Phase = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Cursor = table.Column<int>(type: "INTEGER", nullable: false),
                    Planned = table.Column<bool>(type: "INTEGER", nullable: false),
                    GroupId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CountsJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ModifiedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyImportRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LegacyGroupImportJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ModifiedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    NextAttemptOn = table.Column<long>(type: "INTEGER", nullable: false),
                    LockedUntil = table.Column<long>(type: "INTEGER", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    FinishedOn = table.Column<long>(type: "INTEGER", nullable: true),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyGroupImportJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegacyGroupImportJobs_LegacyImportRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "LegacyImportRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LegacyImportLogLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    At = table.Column<long>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyImportLogLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegacyImportLogLines_LegacyImportRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "LegacyImportRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LegacyImportReviewItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    RunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    LegacyId = table.Column<int>(type: "INTEGER", nullable: false),
                    ParentLegacyId = table.Column<int>(type: "INTEGER", nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    CaseCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ImageCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LegacyImportReviewItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LegacyImportReviewItems_LegacyImportRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "LegacyImportRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyGroupImportJobs_RunId",
                table: "LegacyGroupImportJobs",
                column: "RunId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LegacyGroupImportJobs_Status_FinishedOn",
                table: "LegacyGroupImportJobs",
                columns: new[] { "Status", "FinishedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyGroupImportJobs_Status_NextAttemptOn",
                table: "LegacyGroupImportJobs",
                columns: new[] { "Status", "NextAttemptOn" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyImportLogLines_RunId_At",
                table: "LegacyImportLogLines",
                columns: new[] { "RunId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyImportReviewItems_RunId_Kind_LegacyId",
                table: "LegacyImportReviewItems",
                columns: new[] { "RunId", "Kind", "LegacyId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LegacyImportRuns_LegacyGroupId",
                table: "LegacyImportRuns",
                column: "LegacyGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_LegacyImportRuns_StartedOn",
                table: "LegacyImportRuns",
                column: "StartedOn");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LegacyGroupImportJobs");

            migrationBuilder.DropTable(
                name: "LegacyImportLogLines");

            migrationBuilder.DropTable(
                name: "LegacyImportReviewItems");

            migrationBuilder.DropTable(
                name: "LegacyImportRuns");
        }
    }
}
