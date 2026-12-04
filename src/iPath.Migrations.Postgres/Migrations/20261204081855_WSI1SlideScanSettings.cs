using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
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
            UPDATE communities
            SET settings = jsonb_set(settings, '{SlideScanUpload}', 'true'::jsonb, true),
                version = version + 1
            WHERE EXISTS (
                SELECT 1
                FROM groups g
                JOIN cases c ON c.group_id = g.id
                JOIN case_documents d ON d.case_id = c.id
                JOIN case_images i ON i.id = d.id
                WHERE g.community_id = communities.id
                  AND d.kind = 'Wsi'
                  AND c.state <> 'Removed'
                  AND c.trashed_on IS NULL)
              AND NOT (settings ? 'SlideScanUpload');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the JSON property stays in the settings (an older build ignores it) and the version stays where it moved.
        }
    }
}
