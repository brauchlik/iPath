using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class UiP3GroupBlindAndProfileTitle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "UserProfiles",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BlindOpinions",
                table: "Groups",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "BlindOpinionsSetOn",
                table: "Groups",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Groups",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "Groups",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "ImportedOn",
                table: "GroupMembers",
                type: "INTEGER",
                nullable: true);

            // The group's blind opinions setting from its cases' stored legacy flags: Default where strictly more than half of
            // them have it, Optional where at least one has it, otherwise Never. Provisional (UI P3).
            migrationBuilder.Sql(@"UPDATE ""Groups"" SET ""BlindOpinions"" = CASE
    WHEN (SELECT COUNT(*) FROM ""Cases"" c WHERE c.""GroupId"" = ""Groups"".""Id"" AND c.""CommentsHiddenUntilOwnComment"" = 1) * 2
         > (SELECT COUNT(*) FROM ""Cases"" c WHERE c.""GroupId"" = ""Groups"".""Id"") THEN 'Default'
    WHEN EXISTS (SELECT 1 FROM ""Cases"" c WHERE c.""GroupId"" = ""Groups"".""Id"" AND c.""CommentsHiddenUntilOwnComment"" = 1) THEN 'Optional'
    ELSE 'Never' END;");

            // Group memberships the legacy import wrote: made by the system, for a user with a legacy login. They have no real
            // join date.
            migrationBuilder.Sql(@"UPDATE ""GroupMembers"" SET ""ImportedOn"" = ""CreatedOn""
WHERE ""CreatedBy"" = 'system'
  AND ""UserId"" IN (SELECT ""UserId"" FROM ""UserLogins"" WHERE ""LoginProvider"" = 'iPath.Legacy');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Title",
                table: "UserProfiles");

            migrationBuilder.DropColumn(
                name: "BlindOpinions",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "BlindOpinionsSetOn",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "ImportedOn",
                table: "GroupMembers");
        }
    }
}
