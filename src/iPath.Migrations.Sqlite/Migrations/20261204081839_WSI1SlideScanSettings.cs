using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class WSI1SlideScanSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"-- WSI1: the one-time update. Slide Scan upload (default off) is switched on for every community that already holds at least one stored Wsi file in a live case of one of
            -- its groups (a case that is not removed and not in the trash; a Wsi document with its file row). Set-based and idempotent (the property is set to true, so a second run
            -- changes nothing: only a community whose property is still ABSENT is touched, so a value an admin already set is never overwritten). The version moves like any settings save, so an admin page that is open sees a stale version. Nothing else is touched.
            UPDATE ""Communities""
            SET ""Settings"" = json_set(""Settings"", '$.SlideScanUpload', json('true')),
                ""Version"" = ""Version"" + 1
            WHERE EXISTS (
                SELECT 1
                FROM ""Groups"" g
                JOIN ""Cases"" c ON c.""GroupId"" = g.""Id""
                JOIN ""CaseDocuments"" d ON d.""CaseId"" = c.""Id""
                JOIN ""CaseImages"" i ON i.""Id"" = d.""Id""
                WHERE g.""CommunityId"" = ""Communities"".""Id""
                  AND d.""Kind"" = 'Wsi'
                  AND c.""State"" <> 'Removed'
                  AND c.""TrashedOn"" IS NULL)
              AND json_type(""Settings"", '$.SlideScanUpload') IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the JSON property stays in the settings (an older build ignores it) and the version stays where it moved.
        }
    }
}
