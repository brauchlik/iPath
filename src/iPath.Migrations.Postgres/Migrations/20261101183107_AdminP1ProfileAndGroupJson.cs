using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iPath.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AdminP1ProfileAndGroupJson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "data",
                table: "user_profiles",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "settings",
                table: "groups",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");
            migrationBuilder.Sql(@"UPDATE user_profiles SET data = jsonb_build_object('FirstName', first_name, 'FamilyName', family_name, 'Initials', initials, 'Specialisation', specialisation, 'Organisation', organisation, 'Street', street, 'PostalCode', postal_code, 'City', city, 'Country', country, 'Phone', phone, 'Title', title, 'IsConsultant', false);");

            migrationBuilder.Sql(@"UPDATE groups SET settings = jsonb_build_object('Description', description, 'BlindOpinions', blind_opinions);");

            migrationBuilder.DropColumn(
                name: "city",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "country",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "family_name",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "first_name",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "initials",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "organisation",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "phone",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "postal_code",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "specialisation",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "street",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "title",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "blind_opinions",
                table: "groups");

            migrationBuilder.DropColumn(
                name: "description",
                table: "groups");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "city",
                table: "user_profiles",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "country",
                table: "user_profiles",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "family_name",
                table: "user_profiles",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "first_name",
                table: "user_profiles",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "initials",
                table: "user_profiles",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "organisation",
                table: "user_profiles",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "phone",
                table: "user_profiles",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "postal_code",
                table: "user_profiles",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "specialisation",
                table: "user_profiles",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "street",
                table: "user_profiles",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "title",
                table: "user_profiles",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "blind_opinions",
                table: "groups",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "groups",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
            migrationBuilder.Sql(@"UPDATE user_profiles SET first_name = data->>'FirstName', family_name = data->>'FamilyName', initials = data->>'Initials', specialisation = data->>'Specialisation', organisation = data->>'Organisation', phone = data->>'Phone', street = data->>'Street', postal_code = data->>'PostalCode', city = data->>'City', country = data->>'Country', title = data->>'Title';");

            migrationBuilder.Sql(@"UPDATE groups SET description = settings->>'Description', blind_opinions = COALESCE(settings->>'BlindOpinions', 'Optional');");

            migrationBuilder.DropColumn(
                name: "data",
                table: "user_profiles");

            migrationBuilder.DropColumn(
                name: "settings",
                table: "groups");
        }
    }
}
