using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ADMIN2FA1TwoFactor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "user_two_factors",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    protected_secret = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    pending_secret = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    pending_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    enabled_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    enrolment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_used_step = table.Column<long>(type: "bigint", nullable: false),
                    recovery_code_hashes = table.Column<string>(type: "character varying(650)", maxLength: 650, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_two_factors", x => x.id);
                    table.ForeignKey(
                        name: "fk_user_two_factors_users_id",
                        column: x => x.id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "user_two_factors");
        }
    }
}
