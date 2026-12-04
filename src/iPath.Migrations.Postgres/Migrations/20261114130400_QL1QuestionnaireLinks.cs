using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class QL1QuestionnaireLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "community_questionnaire_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    community_id = table.Column<Guid>(type: "uuid", nullable: false),
                    body_site_filter = table.Column<string[]>(type: "text[]", nullable: true),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    questionnaire_id = table.Column<Guid>(type: "uuid", nullable: false),
                    usage = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    explicit_version = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_community_questionnaire_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_community_questionnaire_links_communities_community_id",
                        column: x => x.community_id,
                        principalTable: "communities",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_community_questionnaire_links_questionnaires_questionnaire_",
                        column: x => x.questionnaire_id,
                        principalTable: "questionnaires",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "group_questionnaire_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    questionnaire_id = table.Column<Guid>(type: "uuid", nullable: false),
                    usage = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    explicit_version = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_questionnaire_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_group_questionnaire_links_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_group_questionnaire_links_questionnaires_questionnaire_id",
                        column: x => x.questionnaire_id,
                        principalTable: "questionnaires",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_community_questionnaire_links_community_id_questionnaire_id",
                table: "community_questionnaire_links",
                columns: new[] { "community_id", "questionnaire_id", "usage" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_community_questionnaire_links_community_id_usage",
                table: "community_questionnaire_links",
                columns: new[] { "community_id", "usage" });

            migrationBuilder.CreateIndex(
                name: "ix_community_questionnaire_links_questionnaire_id",
                table: "community_questionnaire_links",
                column: "questionnaire_id");

            migrationBuilder.CreateIndex(
                name: "ix_group_questionnaire_links_group_id_questionnaire_id_usage",
                table: "group_questionnaire_links",
                columns: new[] { "group_id", "questionnaire_id", "usage" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_group_questionnaire_links_group_id_usage",
                table: "group_questionnaire_links",
                columns: new[] { "group_id", "usage" });

            migrationBuilder.CreateIndex(
                name: "ix_group_questionnaire_links_questionnaire_id",
                table: "group_questionnaire_links",
                column: "questionnaire_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "community_questionnaire_links");

            migrationBuilder.DropTable(
                name: "group_questionnaire_links");
        }
    }
}
