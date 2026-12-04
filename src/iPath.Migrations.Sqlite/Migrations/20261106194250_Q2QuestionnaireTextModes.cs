using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class Q2QuestionnaireTextModes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Q2: the text modes are AnswerList and Template. Q1's PlainList is the answer list; its two case-description modes had no
            // text behind them and become Template (without a template, so readers still get the answer list). Every row gets Templates.
            migrationBuilder.Sql("""
                UPDATE "Questionnaires" SET "Settings" = json_set("Settings",
                    '$.TextMode', CASE WHEN json_extract("Settings", '$.TextMode') IN ('PlainList', 'AnswerList') THEN 'AnswerList' ELSE 'Template' END,
                    '$.Templates', json(COALESCE(json_extract("Settings", '$.Templates'), '[]')));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lossy: Template goes back to CaseDescriptionCompact (an Expanded row comes back as Compact) and the templates are dropped.
            migrationBuilder.Sql("""
                UPDATE "Questionnaires" SET "Settings" = json_remove(json_set("Settings",
                    '$.TextMode', CASE WHEN json_extract("Settings", '$.TextMode') = 'AnswerList' THEN 'PlainList' ELSE 'CaseDescriptionCompact' END),
                    '$.Templates');
                """);
        }
    }
}
