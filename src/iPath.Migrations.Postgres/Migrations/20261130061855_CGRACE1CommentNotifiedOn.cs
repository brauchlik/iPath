using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class CGRACE1CommentNotifiedOn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "notified_on",
                table: "comments",
                type: "timestamp with time zone",
                nullable: true);

            // No backfill: every comment that exists now counts as told (nothing old is sent). The comment's own end of grace time is the value.
            migrationBuilder.Sql("UPDATE comments SET notified_on = editable_until;");

            migrationBuilder.CreateIndex(
                name: "ix_comments_notified_on_editable_until",
                table: "comments",
                columns: new[] { "notified_on", "editable_until" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_comments_notified_on_editable_until",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "notified_on",
                table: "comments");
        }
    }
}
