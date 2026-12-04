using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class TOKEN2ApiTokenSubject : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CreatedById",
                table: "ApiTokens",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Existing tokens (TOKEN1) act as their creator: both columns hold the same account, before the foreign key is added.
            migrationBuilder.Sql("UPDATE \"ApiTokens\" SET \"CreatedById\" = \"AccountId\"");

            migrationBuilder.CreateIndex(
                name: "IX_ApiTokens_CreatedById",
                table: "ApiTokens",
                column: "CreatedById");

            migrationBuilder.AddForeignKey(
                name: "FK_ApiTokens_Users_CreatedById",
                table: "ApiTokens",
                column: "CreatedById",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ApiTokens_Users_CreatedById",
                table: "ApiTokens");

            migrationBuilder.DropIndex(
                name: "IX_ApiTokens_CreatedById",
                table: "ApiTokens");

            migrationBuilder.DropColumn(
                name: "CreatedById",
                table: "ApiTokens");
        }
    }
}
