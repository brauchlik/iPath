using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class K1aCommentType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Type",
                table: "Comments",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Comment");

            // The one default rule (Comment.DefaultType), in SQL so no tracked entity is touched: a comment on an image is a Note.
            migrationBuilder.Sql("UPDATE \"Comments\" SET \"Type\" = 'Note' WHERE \"DocumentId\" IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Type",
                table: "Comments");
        }
    }
}
