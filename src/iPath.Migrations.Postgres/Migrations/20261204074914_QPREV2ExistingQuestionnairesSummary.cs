using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class QPREV2ExistingQuestionnairesSummary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // QPREV2: data only. Existing questionnaires still on the answer list get the text mode Summary (the maintainer, 4 Dec). Template and
            // Summary rows are not touched, so running it again changes nothing; AnswerList stays a valid choice for authors.
            migrationBuilder.Sql("""
                UPDATE questionnaires SET settings = jsonb_set(settings, '{TextMode}', to_jsonb('Summary'::text))
                WHERE settings->>'TextMode' = 'AnswerList';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: after Up nobody can tell a row that was switched from one a user chose, and a questionnaire created since
            // starts with Summary. Rows keep their mode; an author can set the answer list in the settings tab.
        }
    }
}
