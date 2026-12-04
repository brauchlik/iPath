using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class K1aCommentType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "type",
                table: "comments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Comment");

            // The one default rule (Comment.DefaultType), in SQL so no tracked entity is touched: a comment on an image is a Note.
            migrationBuilder.Sql("UPDATE comments SET type = 'Note' WHERE document_id IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "type",
                table: "comments");
        }
    }
}
