using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class M1MembershipGrid : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BanReason",
                table: "GroupMembers",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Consultant",
                table: "GroupMembers",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Role",
                table: "GroupMembers",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Member");

            migrationBuilder.AddColumn<string>(
                name: "BanReason",
                table: "CommunityMemberships",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            // One row per user and group: a moderator with a member row makes that row a Moderator (ImportedOn kept); one without
            // gets a new row, ImportedOn null, with the moderator row's id and audit fields.
            migrationBuilder.Sql(@"UPDATE GroupMembers SET Role = 'Moderator'
WHERE EXISTS (SELECT 1 FROM GroupModerators m WHERE m.GroupId = GroupMembers.GroupId AND m.UserId = GroupMembers.UserId);");
            migrationBuilder.Sql(@"INSERT INTO GroupMembers (Id, GroupId, UserId, Role, Consultant, BanReason, ImportedOn, CreatedBy, CreatedOn, ModifiedBy, ModifiedOn)
SELECT m.Id, m.GroupId, m.UserId, 'Moderator', 0, NULL, NULL, m.CreatedBy, m.CreatedOn, m.ModifiedBy, m.ModifiedOn
FROM GroupModerators m
WHERE NOT EXISTS (SELECT 1 FROM GroupMembers g WHERE g.GroupId = m.GroupId AND g.UserId = m.UserId);");

            migrationBuilder.DropTable(
                name: "GroupModerators");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lossy by design: the old shape has no ban and no per-row role. Moderators go back to the moderator table (a row made only
            // for a moderator stays behind as a member row too, ImportedOn null); Banned rows, group and community, are DROPPED, never
            // turned into memberships. Consultant flags and ban reasons are lost. Note that dropping a COMMUNITY ban lifts it: the
            // user's member and moderator rows in that community's groups, which the resolver hid while the ban lasted, are live again.
            migrationBuilder.CreateTable(
                name: "GroupModerators",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    GroupId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ModifiedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ModifiedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupModerators", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GroupModerators_Groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GroupModerators_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GroupModerators_GroupId_UserId",
                table: "GroupModerators",
                columns: new[] { "GroupId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GroupModerators_UserId",
                table: "GroupModerators",
                column: "UserId");

            migrationBuilder.Sql(@"INSERT INTO GroupModerators (Id, GroupId, UserId, CreatedBy, CreatedOn, ModifiedBy, ModifiedOn)
SELECT Id, GroupId, UserId, CreatedBy, CreatedOn, ModifiedBy, ModifiedOn FROM GroupMembers WHERE Role = 'Moderator';");
            migrationBuilder.Sql(@"DELETE FROM GroupMembers WHERE Role = 'Banned';");
            migrationBuilder.Sql(@"DELETE FROM CommunityMemberships WHERE Role = 'Banned';");

            migrationBuilder.DropColumn(
                name: "BanReason",
                table: "GroupMembers");

            migrationBuilder.DropColumn(
                name: "Consultant",
                table: "GroupMembers");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "GroupMembers");

            migrationBuilder.DropColumn(
                name: "BanReason",
                table: "CommunityMemberships");
        }
    }
}
