using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class QL2DropExplicitVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "explicit_version",
                table: "group_questionnaire_links");

            migrationBuilder.DropColumn(
                name: "explicit_version",
                table: "community_questionnaire_links");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "explicit_version",
                table: "group_questionnaire_links",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "explicit_version",
                table: "community_questionnaire_links",
                type: "integer",
                nullable: true);
        }
    }
}
