using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class STORE3CaseJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CaseJsonChange",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CaseId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChangedOn = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseJsonChange", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExternalCaseJson",
                columns: table => new
                {
                    ProfileId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    CaseId = table.Column<Guid>(type: "TEXT", nullable: false),
                    WrittenOn = table.Column<long>(type: "INTEGER", nullable: true),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SyncAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    SyncFailedOn = table.Column<long>(type: "INTEGER", nullable: true),
                    SyncError = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalCaseJson", x => new { x.ProfileId, x.CaseId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_CaseJsonChange_CaseId",
                table: "CaseJsonChange",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseJsonChange_ChangedOn",
                table: "CaseJsonChange",
                column: "ChangedOn");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCaseJson_CaseId",
                table: "ExternalCaseJson",
                column: "CaseId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CaseJsonChange");

            migrationBuilder.DropTable(
                name: "ExternalCaseJson");
        }
    }
}
