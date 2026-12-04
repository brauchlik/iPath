using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class DocumentTree : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "FoldersAllowed",
                table: "Groups",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ImportedOn",
                table: "Groups",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FoldersAllowed",
                table: "Communities",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "LegacyId",
                table: "Communities",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ImportedOn",
                table: "Comments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LegacyId",
                table: "Comments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ImportedOn",
                table: "Cases",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ContentHash",
                table: "CaseImages",
                type: "TEXT",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 64);

            migrationBuilder.CreateTable(
                name: "CaseDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CaseId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ParentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 10000, nullable: true),
                    LegacyId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ModifiedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseDocuments_CaseDocuments_ParentId",
                        column: x => x.ParentId,
                        principalTable: "CaseDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseDocuments_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "GroupCommunityLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GroupId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CommunityId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ModifiedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupCommunityLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GroupCommunityLinks_Communities_CommunityId",
                        column: x => x.CommunityId,
                        principalTable: "Communities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GroupCommunityLinks_Groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Communities_LegacyId",
                table: "Communities",
                column: "LegacyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Comments_LegacyId",
                table: "Comments",
                column: "LegacyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseImages_CaseId",
                table: "CaseImages",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseDocuments_CaseId_ParentId_SortOrder",
                table: "CaseDocuments",
                columns: new[] { "CaseId", "ParentId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseDocuments_LegacyId",
                table: "CaseDocuments",
                column: "LegacyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseDocuments_ParentId",
                table: "CaseDocuments",
                column: "ParentId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupCommunityLinks_CommunityId",
                table: "GroupCommunityLinks",
                column: "CommunityId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupCommunityLinks_GroupId_CommunityId",
                table: "GroupCommunityLinks",
                columns: new[] { "GroupId", "CommunityId" },
                unique: true);

            // Every existing image becomes a root-level Image document with its own id and order.
            migrationBuilder.Sql(
                "INSERT INTO \"CaseDocuments\" (\"Id\", \"CaseId\", \"ParentId\", \"SortOrder\", \"Kind\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") SELECT \"Id\", \"CaseId\", NULL, \"SortOrder\", 'Image', \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\" FROM \"CaseImages\"");

            migrationBuilder.DropIndex(
                name: "IX_CaseImages_CaseId_SortOrder",
                table: "CaseImages");

            migrationBuilder.DropColumn(
                name: "SortOrder",
                table: "CaseImages");

            migrationBuilder.AddForeignKey(
                name: "FK_CaseImages_CaseDocuments_Id",
                table: "CaseImages",
                column: "Id",
                principalTable: "CaseDocuments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CaseImages_CaseDocuments_Id",
                table: "CaseImages");

            migrationBuilder.DropTable(
                name: "CaseDocuments");

            migrationBuilder.DropTable(
                name: "GroupCommunityLinks");

            migrationBuilder.DropIndex(
                name: "IX_Communities_LegacyId",
                table: "Communities");

            migrationBuilder.DropIndex(
                name: "IX_Comments_LegacyId",
                table: "Comments");

            migrationBuilder.DropIndex(
                name: "IX_CaseImages_CaseId",
                table: "CaseImages");

            migrationBuilder.DropColumn(
                name: "FoldersAllowed",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "ImportedOn",
                table: "Groups");

            migrationBuilder.DropColumn(
                name: "FoldersAllowed",
                table: "Communities");

            migrationBuilder.DropColumn(
                name: "LegacyId",
                table: "Communities");

            migrationBuilder.DropColumn(
                name: "ImportedOn",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "LegacyId",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "ImportedOn",
                table: "Cases");

            migrationBuilder.AlterColumn<string>(
                name: "ContentHash",
                table: "CaseImages",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SortOrder",
                table: "CaseImages",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_CaseImages_CaseId_SortOrder",
                table: "CaseImages",
                columns: new[] { "CaseId", "SortOrder" });
        }
    }
}
