using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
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
UPDATE communities
SET settings = settings || CASE
    WHEN COALESCE((settings->>'CaseDetailsInMailSubject')::boolean, true) = false
         AND COALESCE((settings->>'CaseTitleInMailSubject')::boolean, true) = false
        THEN '{""SummaryTemplate"":""-""}'::jsonb
    WHEN COALESCE((settings->>'CaseDetailsInMailSubject')::boolean, true) = false
        THEN '{""SummaryTemplate"":""{title}""}'::jsonb
    ELSE '{""SummaryTemplate"":""{bodySite} ({bodySiteCode}) · {materialKind} · {age} {sex}""}'::jsonb
END,
    version = version + 1
WHERE (settings ? 'CaseDetailsInMailSubject' OR settings ? 'CaseTitleInMailSubject')
  AND NOT (settings ? 'SummaryTemplate')
  AND (COALESCE((settings->>'CaseDetailsInMailSubject')::boolean, true) = false
       OR COALESCE((settings->>'CaseTitleInMailSubject')::boolean, true) = false);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the switches are retired; an older build ignores the summary template.
        }
    }
}
