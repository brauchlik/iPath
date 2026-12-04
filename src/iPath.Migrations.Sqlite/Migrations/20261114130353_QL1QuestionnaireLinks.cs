using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class QL1QuestionnaireLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CommunityQuestionnaireLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CommunityId = table.Column<Guid>(type: "TEXT", nullable: false),
                    BodySiteFilter = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ModifiedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Usage = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Priority = table.Column<int>(type: "INTEGER", nullable: false),
                    ExplicitVersion = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CommunityQuestionnaireLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CommunityQuestionnaireLinks_Communities_CommunityId",
                        column: x => x.CommunityId,
                        principalTable: "Communities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CommunityQuestionnaireLinks_Questionnaires_QuestionnaireId",
                        column: x => x.QuestionnaireId,
                        principalTable: "Questionnaires",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GroupQuestionnaireLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    GroupId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ModifiedOn = table.Column<long>(type: "INTEGER", nullable: false),
                    ModifiedBy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    QuestionnaireId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Usage = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    Priority = table.Column<int>(type: "INTEGER", nullable: false),
                    ExplicitVersion = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupQuestionnaireLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GroupQuestionnaireLinks_Groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GroupQuestionnaireLinks_Questionnaires_QuestionnaireId",
                        column: x => x.QuestionnaireId,
                        principalTable: "Questionnaires",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CommunityQuestionnaireLinks_CommunityId_QuestionnaireId_Usage",
                table: "CommunityQuestionnaireLinks",
                columns: new[] { "CommunityId", "QuestionnaireId", "Usage" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CommunityQuestionnaireLinks_CommunityId_Usage",
                table: "CommunityQuestionnaireLinks",
                columns: new[] { "CommunityId", "Usage" });

            migrationBuilder.CreateIndex(
                name: "IX_CommunityQuestionnaireLinks_QuestionnaireId",
                table: "CommunityQuestionnaireLinks",
                column: "QuestionnaireId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupQuestionnaireLinks_GroupId_QuestionnaireId_Usage",
                table: "GroupQuestionnaireLinks",
                columns: new[] { "GroupId", "QuestionnaireId", "Usage" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GroupQuestionnaireLinks_GroupId_Usage",
                table: "GroupQuestionnaireLinks",
                columns: new[] { "GroupId", "Usage" });

            migrationBuilder.CreateIndex(
                name: "IX_GroupQuestionnaireLinks_QuestionnaireId",
                table: "GroupQuestionnaireLinks",
                column: "QuestionnaireId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CommunityQuestionnaireLinks");

            migrationBuilder.DropTable(
                name: "GroupQuestionnaireLinks");
        }
    }
}
