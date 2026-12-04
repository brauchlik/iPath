using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class CGRACE1CommentNotifiedOn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "NotifiedOn",
                table: "Comments",
                type: "INTEGER",
                nullable: true);

            // No backfill: every comment that exists now counts as told (nothing old is sent). The comment's own end of grace time is the value.
            migrationBuilder.Sql("UPDATE \"Comments\" SET \"NotifiedOn\" = \"EditableUntil\";");

            migrationBuilder.CreateIndex(
                name: "IX_Comments_NotifiedOn_EditableUntil",
                table: "Comments",
                columns: new[] { "NotifiedOn", "EditableUntil" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Comments_NotifiedOn_EditableUntil",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "NotifiedOn",
                table: "Comments");
        }
    }
}
