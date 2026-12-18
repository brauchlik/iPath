using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class QCOMM1CommunityQuestionnaireText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "templates_json",
                table: "community_questionnaire_links",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text_mode",
                table: "community_questionnaire_links",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "templates_json",
                table: "community_questionnaire_links");

            migrationBuilder.DropColumn(
                name: "text_mode",
                table: "community_questionnaire_links");
        }
    }
}
