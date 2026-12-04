using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class STORE1StorageProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "external_blob",
                columns: table => new
                {
                    profile_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    blob_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    file_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    folder_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_external_blob", x => new { x.profile_id, x.blob_key });
                });

            migrationBuilder.CreateTable(
                name: "external_folder",
                columns: table => new
                {
                    profile_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    folder_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    parent_folder_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    source_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sync_attempts = table.Column<int>(type: "integer", nullable: false),
                    sync_failed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sync_error = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_external_folder", x => new { x.profile_id, x.kind, x.entity_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_external_blob_profile_id_folder_id",
                table: "external_blob",
                columns: new[] { "profile_id", "folder_id" });

            migrationBuilder.CreateIndex(
                name: "ix_external_folder_profile_id_parent_folder_id",
                table: "external_folder",
                columns: new[] { "profile_id", "parent_folder_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "external_blob");

            migrationBuilder.DropTable(
                name: "external_folder");
        }
    }
}
