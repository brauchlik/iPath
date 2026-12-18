using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class QCOMM1CommunityQuestionnaireText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TemplatesJson",
                table: "CommunityQuestionnaireLinks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TextMode",
                table: "CommunityQuestionnaireLinks",
                type: "TEXT",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TemplatesJson",
                table: "CommunityQuestionnaireLinks");

            migrationBuilder.DropColumn(
                name: "TextMode",
                table: "CommunityQuestionnaireLinks");
        }
    }
}
