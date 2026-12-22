using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class SUMTPL1SubjectSwitchMigration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"-- SUMTPL1: the summary template replaces the two new-case subject switches. Set-based and idempotent: only communities that still store one of the
-- switches and have no SummaryTemplate are looked at; a second run changes nothing. The legacy switches stay for the new-comment mail rule. Every other settings key and
-- ModifiedOn are untouched. A deliberately empty summary is stored as the defined value '-' (never null or absent, so an absent override reads as the system default).
UPDATE ""Communities""
SET ""Settings"" = json_set(""Settings"", '$.SummaryTemplate', CASE
        WHEN COALESCE(json_extract(""Settings"", '$.CaseDetailsInMailSubject'), 1) = 0
             AND COALESCE(json_extract(""Settings"", '$.CaseTitleInMailSubject'), 1) = 0
            THEN '-'
        WHEN COALESCE(json_extract(""Settings"", '$.CaseDetailsInMailSubject'), 1) = 0
            THEN '{title}'
        ELSE '{bodySite} ({bodySiteCode}) · {materialKind} · {age} {sex}'
    END),
    ""Version"" = ""Version"" + 1
WHERE (json_type(""Settings"", '$.CaseDetailsInMailSubject') IS NOT NULL
       OR json_type(""Settings"", '$.CaseTitleInMailSubject') IS NOT NULL)
  AND json_type(""Settings"", '$.SummaryTemplate') IS NULL
  AND (COALESCE(json_extract(""Settings"", '$.CaseDetailsInMailSubject'), 1) = 0
       OR COALESCE(json_extract(""Settings"", '$.CaseTitleInMailSubject'), 1) = 0);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the switches are retired; an older build ignores the summary template.
        }
    }
}
