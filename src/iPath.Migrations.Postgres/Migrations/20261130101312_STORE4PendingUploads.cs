using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class STORE4PendingUploads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pending_uploads",
                columns: table => new
                {
                    image_id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_profile_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    blob_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    failed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pending_uploads", x => x.image_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pending_uploads_next_attempt_on",
                table: "pending_uploads",
                column: "next_attempt_on");

            migrationBuilder.CreateIndex(
                name: "ix_pending_uploads_storage_profile_id_created_on",
                table: "pending_uploads",
                columns: new[] { "storage_profile_id", "created_on" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pending_uploads");
        }
    }
}
