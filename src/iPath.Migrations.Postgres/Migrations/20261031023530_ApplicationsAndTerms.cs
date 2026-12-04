using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ApplicationsAndTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "must_accept_terms",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // The accounts that exist before A6 and were created without the general terms: imported ones and those
            // with a Google login (an email registration before A6 had no terms either, but none exist in production).
            migrationBuilder.Sql("UPDATE users SET must_accept_terms = TRUE WHERE imported_on IS NOT NULL OR id IN (SELECT user_id FROM user_logins WHERE login_provider = 'Google')");

            migrationBuilder.CreateTable(
                name: "community_applications",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    community_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    general_terms_version = table.Column<int>(type: "integer", nullable: true),
                    community_terms_version = table.Column<int>(type: "integer", nullable: true),
                    applied_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    granted_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    admins_alerted_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_community_applications", x => x.id);
                    table.ForeignKey(
                        name: "fk_community_applications_communities_community_id",
                        column: x => x.community_id,
                        principalTable: "communities",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_community_applications_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "terms_acceptances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    terms_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    community_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    accepted_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terms_acceptances", x => x.id);
                    table.ForeignKey(
                        name: "fk_terms_acceptances_terms_versions_terms_version_id",
                        column: x => x.terms_version_id,
                        principalTable: "terms_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_terms_acceptances_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_community_applications_community_id_user_id",
                table: "community_applications",
                columns: new[] { "community_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_community_applications_user_id",
                table: "community_applications",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_terms_acceptances_terms_version_id",
                table: "terms_acceptances",
                column: "terms_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_terms_acceptances_user_id_terms_version_id",
                table: "terms_acceptances",
                columns: new[] { "user_id", "terms_version_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "community_applications");

            migrationBuilder.DropTable(
                name: "terms_acceptances");

            migrationBuilder.DropColumn(
                name: "must_accept_terms",
                table: "users");
        }
    }
}
