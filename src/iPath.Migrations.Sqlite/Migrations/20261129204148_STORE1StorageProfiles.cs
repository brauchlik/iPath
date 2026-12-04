using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class STORE1StorageProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExternalBlob",
                columns: table => new
                {
                    ProfileId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    BlobKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    FileId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    FolderId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalBlob", x => new { x.ProfileId, x.BlobKey });
                });

            migrationBuilder.CreateTable(
                name: "ExternalFolder",
                columns: table => new
                {
                    ProfileId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    EntityId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FolderId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ParentFolderId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    SourceName = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    SyncAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    SyncFailedOn = table.Column<long>(type: "INTEGER", nullable: true),
                    SyncError = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalFolder", x => new { x.ProfileId, x.Kind, x.EntityId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalBlob_ProfileId_FolderId",
                table: "ExternalBlob",
                columns: new[] { "ProfileId", "FolderId" });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalFolder_ProfileId_ParentFolderId",
                table: "ExternalFolder",
                columns: new[] { "ProfileId", "ParentFolderId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExternalBlob");

            migrationBuilder.DropTable(
                name: "ExternalFolder");
        }
    }
}
