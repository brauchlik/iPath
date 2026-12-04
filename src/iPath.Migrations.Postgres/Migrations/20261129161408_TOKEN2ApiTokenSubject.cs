using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class TOKEN2ApiTokenSubject : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "created_by_id",
                table: "api_tokens",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Existing tokens (TOKEN1) act as their creator: both columns hold the same account, before the foreign key is added.
            migrationBuilder.Sql("UPDATE api_tokens SET created_by_id = account_id");

            migrationBuilder.CreateIndex(
                name: "ix_api_tokens_created_by_id",
                table: "api_tokens",
                column: "created_by_id");

            migrationBuilder.AddForeignKey(
                name: "fk_api_tokens_users_created_by_id",
                table: "api_tokens",
                column: "created_by_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_api_tokens_users_created_by_id",
                table: "api_tokens");

            migrationBuilder.DropIndex(
                name: "ix_api_tokens_created_by_id",
                table: "api_tokens");

            migrationBuilder.DropColumn(
                name: "created_by_id",
                table: "api_tokens");
        }
    }
}
