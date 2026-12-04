using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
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
                UPDATE questionnaires SET settings = jsonb_set(jsonb_set(settings,
                    '{TextMode}', to_jsonb(CASE WHEN settings->>'TextMode' IN ('PlainList', 'AnswerList') THEN 'AnswerList' ELSE 'Template' END)),
                    '{Templates}', COALESCE(settings->'Templates', '[]'::jsonb));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lossy: Template goes back to CaseDescriptionCompact (an Expanded row comes back as Compact) and the templates are dropped.
            migrationBuilder.Sql("""
                UPDATE questionnaires SET settings = jsonb_set(settings,
                    '{TextMode}', to_jsonb(CASE WHEN settings->>'TextMode' = 'AnswerList' THEN 'PlainList' ELSE 'CaseDescriptionCompact' END)) - 'Templates';
                """);
        }
    }
}
