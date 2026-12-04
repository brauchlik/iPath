using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class M1MembershipGrid : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ban_reason",
                table: "group_members",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "consultant",
                table: "group_members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "role",
                table: "group_members",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Member");

            migrationBuilder.AddColumn<string>(
                name: "ban_reason",
                table: "community_memberships",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            // One row per user and group: a moderator with a member row makes that row a Moderator (ImportedOn kept); one without
            // gets a new row, ImportedOn null, with the moderator row's id and audit fields.
            migrationBuilder.Sql(@"UPDATE group_members SET role = 'Moderator'
WHERE EXISTS (SELECT 1 FROM group_moderators m WHERE m.group_id = group_members.group_id AND m.user_id = group_members.user_id);");
            migrationBuilder.Sql(@"INSERT INTO group_members (id, group_id, user_id, role, consultant, ban_reason, imported_on, created_by, created_on, modified_by, modified_on)
SELECT m.id, m.group_id, m.user_id, 'Moderator', FALSE, NULL, NULL, m.created_by, m.created_on, m.modified_by, m.modified_on
FROM group_moderators m
WHERE NOT EXISTS (SELECT 1 FROM group_members g WHERE g.group_id = m.group_id AND g.user_id = m.user_id);");

            migrationBuilder.DropTable(
                name: "group_moderators");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lossy by design: the old shape has no ban and no per-row role. Moderators go back to the moderator table (a row made only
            // for a moderator stays behind as a member row too, ImportedOn null); Banned rows, group and community, are DROPPED, never
            // turned into memberships. Consultant flags and ban reasons are lost. Note that dropping a COMMUNITY ban lifts it: the
            // user's member and moderator rows in that community's groups, which the resolver hid while the ban lasted, are live again.
            migrationBuilder.CreateTable(
                name: "group_moderators",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_moderators", x => x.id);
                    table.ForeignKey(
                        name: "fk_group_moderators_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_group_moderators_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_group_moderators_group_id_user_id",
                table: "group_moderators",
                columns: new[] { "group_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_group_moderators_user_id",
                table: "group_moderators",
                column: "user_id");

            migrationBuilder.Sql(@"INSERT INTO group_moderators (id, group_id, user_id, created_by, created_on, modified_by, modified_on)
SELECT id, group_id, user_id, created_by, created_on, modified_by, modified_on FROM group_members WHERE role = 'Moderator';");
            migrationBuilder.Sql(@"DELETE FROM group_members WHERE role = 'Banned';");
            migrationBuilder.Sql(@"DELETE FROM community_memberships WHERE role = 'Banned';");

            migrationBuilder.DropColumn(
                name: "ban_reason",
                table: "group_members");

            migrationBuilder.DropColumn(
                name: "consultant",
                table: "group_members");

            migrationBuilder.DropColumn(
                name: "role",
                table: "group_members");

            migrationBuilder.DropColumn(
                name: "ban_reason",
                table: "community_memberships");
        }
    }
}
