using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class QL2DropExplicitVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExplicitVersion",
                table: "GroupQuestionnaireLinks");

            migrationBuilder.DropColumn(
                name: "ExplicitVersion",
                table: "CommunityQuestionnaireLinks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ExplicitVersion",
                table: "GroupQuestionnaireLinks",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExplicitVersion",
                table: "CommunityQuestionnaireLinks",
                type: "INTEGER",
                nullable: true);
        }
    }
}
