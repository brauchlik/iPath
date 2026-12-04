using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class D1Decisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MustChangePassword",
                table: "Users",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "CommentGraceMinutes",
                table: "Communities",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "EditableUntil",
                table: "Comments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "LockedAt",
                table: "Comments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TrashedOn",
                table: "Cases",
                type: "INTEGER",
                nullable: true);

            // Comments written before D1 count as old: their grace time ended when they were posted.
            migrationBuilder.Sql("UPDATE \"Comments\" SET \"EditableUntil\" = \"PostedOn\";");

            migrationBuilder.CreateTable(
                name: "SignInFailures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Address = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    OccurredOn = table.Column<long>(type: "INTEGER", nullable: false),
                    BlockedUntil = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignInFailures", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Cases_State_TrashedOn",
                table: "Cases",
                columns: new[] { "State", "TrashedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_SignInFailures_Address_OccurredOn",
                table: "SignInFailures",
                columns: new[] { "Address", "OccurredOn" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SignInFailures");

            migrationBuilder.DropIndex(
                name: "IX_Cases_State_TrashedOn",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "MustChangePassword",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CommentGraceMinutes",
                table: "Communities");

            migrationBuilder.DropColumn(
                name: "EditableUntil",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "LockedAt",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "TrashedOn",
                table: "Cases");
        }
    }
}
