using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class UiP3GroupBlindAndProfileTitle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "title",
                table: "user_profiles",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "blind_opinions",
                table: "groups",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "blind_opinions_set_on",
                table: "groups",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "groups",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "groups",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "imported_on",
                table: "group_members",
                type: "timestamp with time zone",
                nullable: true);

            // The group's blind opinions setting from its cases' stored legacy flags: Default where strictly more than half of
            // them have it, Optional where at least one has it, otherwise Never. Provisional (UI P3).
            migrationBuilder.Sql(@"UPDATE groups g SET blind_opinions = CASE
    WHEN (SELECT COUNT(*) FROM cases c WHERE c.group_id = g.id AND c.comments_hidden_until_own_comment) * 2
         > (SELECT COUNT(*) FROM cases c WHERE c.group_id = g.id) THEN 'Default'
    WHEN EXISTS (SELECT 1 FROM cases c WHERE c.group_id = g.id AND c.comments_hidden_until_own_comment) THEN 'Optional'
    ELSE 'Never' END;");

            // Group memberships the legacy import wrote: made by the system, for a user with a legacy login. They have no real
            // join date.
            migrationBuilder.Sql(@"UPDATE group_members SET imported_on = created_on
WHERE created_by = 'system'
  AND user_id IN (SELECT user_id FROM user_logins WHERE login_provider = 'iPath.Legacy');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "title",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "blind_opinions",
                table: "groups");

            migrationBuilder.DropColumn(
                name: "blind_opinions_set_on",
                table: "groups");

            migrationBuilder.DropColumn(
                name: "description",
                table: "groups");

            migrationBuilder.DropColumn(
                name: "version",
                table: "groups");

            migrationBuilder.DropColumn(
                name: "imported_on",
                table: "group_members");
        }
    }
}
