using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class UPLINK1UploadLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UploadLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CaseId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedById = table.Column<Guid>(type: "TEXT", nullable: false),
                    TokenHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    DisplayPrefix = table.Column<string>(type: "TEXT", maxLength: 12, nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresOn = table.Column<long>(type: "INTEGER", nullable: false),
                    LastUsedOn = table.Column<long>(type: "INTEGER", nullable: true),
                    RevokedOn = table.Column<long>(type: "INTEGER", nullable: true),
                    RevokedBy = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    RevokeReason = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UploadLinks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UploadLinks_CaseId",
                table: "UploadLinks",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_UploadLinks_CreatedById",
                table: "UploadLinks",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_UploadLinks_TokenHash",
                table: "UploadLinks",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UploadLinks");
        }
    }
}
